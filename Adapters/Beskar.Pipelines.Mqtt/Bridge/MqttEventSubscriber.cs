using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Beskar.Mqtt.Common.Handlers.Contexts;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Security;
using Beskar.Pipelines.Mqtt.Serialization;

namespace Beskar.Pipelines.Mqtt.Bridge;

/// <summary>
/// Subscribes to distributed pipeline events over MQTT v5.0 with optional topic-bound HMAC-SHA256 verification,
/// self-echo filtering, envelope extraction, and reflection-free deserialization.
/// </summary>
public sealed class MqttEventSubscriber : IAsyncDisposable, IDisposable
{
   private readonly IMqttClient _client;
   private readonly IMqttEventSerializer _serializer;
   private readonly MqttPipelineOptions _options;
   private readonly string _eventsTopicPrefix;
   private readonly byte[] _signatureHeaderUtf8;
   private readonly byte[]? _hmacKey;
   private readonly Lock _keyLock = new();
   private readonly Lock _subsLock = new();
   private readonly HashSet<MqttSubscriptionHandle> _subscriptions = [];

   private long _totalReceived;
   private long _totalRejected;
   private int _disposed;

   /// <summary>Initializes a new <see cref="MqttEventSubscriber"/>.</summary>
   public MqttEventSubscriber(
      IMqttClient client,
      IMqttEventSerializer serializer,
      MqttPipelineOptions? options = null)
   {
      ArgumentNullException.ThrowIfNull(client);
      ArgumentNullException.ThrowIfNull(serializer);

      _client = client;
      _serializer = serializer;
      _options = options ?? new MqttPipelineOptions();

      ArgumentException.ThrowIfNullOrWhiteSpace(_options.NodeId);

      var prefix = MqttPipelineSignature.NormalizePrefix(_options.TopicPrefix, nameof(options));
      _eventsTopicPrefix = $"{prefix}/events/";

      var headerName = string.IsNullOrWhiteSpace(_options.SignatureHeaderName)
         ? "x-beskar-signature"
         : _options.SignatureHeaderName;

      _signatureHeaderUtf8 = Encoding.UTF8.GetBytes(headerName);

      if (!string.IsNullOrEmpty(_options.HmacSecret))
      {
         _hmacKey = Encoding.UTF8.GetBytes(_options.HmacSecret);
      }
   }

   /// <summary>Total verified incoming distributed events delivered to handlers.</summary>
   public long TotalReceived => Volatile.Read(ref _totalReceived);

   /// <summary>Total incoming messages rejected due to invalid HMAC signature or malformed payload.</summary>
   public long TotalRejected => Volatile.Read(ref _totalRejected);

   /// <summary>Subscribes a typed handler to <c>{TopicPrefix}/events/{topicFilter}</c>.</summary>
   public ValueTask<IAsyncDisposable> SubscribeAsync<TEvent>(
      string topicFilter,
      Func<MqttEventEnvelope, TEvent, CancellationToken, ValueTask> handler,
      CancellationToken ct = default)
      where TEvent : IEvent
   {
      ArgumentNullException.ThrowIfNull(handler);

      return SubscribeCoreAsync(
         topicFilter,
         async (envelope, context, token) =>
         {
            TEvent? deserialized;

            try
            {
               deserialized = _serializer.Deserialize<TEvent>(context.Message.Payload.Span);
            }
            catch (JsonException)
            {
               Reject(context, context.Message.Topic, PubAckReasonCode.PayloadFormatInvalid, "Malformed event JSON payload.");
               return;
            }

            if (deserialized is null)
            {
               Reject(context, context.Message.Topic, PubAckReasonCode.PayloadFormatInvalid, "Event payload deserialized to null.");
               return;
            }

            await handler(envelope, deserialized, token).ConfigureAwait(false);
            Interlocked.Increment(ref _totalReceived);
         },
         ct);
   }

   /// <summary>Subscribes a raw payload handler to <c>{TopicPrefix}/events/{topicFilter}</c>.</summary>
   public ValueTask<IAsyncDisposable> SubscribeRawAsync(
      string topicFilter,
      Func<MqttEventEnvelope, ReadOnlyMemory<byte>, CancellationToken, ValueTask> handler,
      CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(handler);

      return SubscribeCoreAsync(
         topicFilter,
         async (envelope, context, token) =>
         {
            await handler(envelope, context.Message.Payload, token).ConfigureAwait(false);
            Interlocked.Increment(ref _totalReceived);
         },
         ct);
   }

   /// <inheritdoc />
   public void Dispose()
      => DisposeAsync().AsTask().GetAwaiter().GetResult();

   /// <inheritdoc />
   public async ValueTask DisposeAsync()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      MqttSubscriptionHandle[] active;

      lock (_subsLock)
      {
         active = [.. _subscriptions];
         _subscriptions.Clear();
      }

      for (var i = 0; i < active.Length; i++)
      {
         await active[i].DisposeAsync().ConfigureAwait(false);
      }

      lock (_keyLock)
      {
         if (_hmacKey is not null)
         {
            CryptographicOperations.ZeroMemory(_hmacKey);
         }
      }
   }

   private async ValueTask<IAsyncDisposable> SubscribeCoreAsync(
      string topicFilter,
      Func<MqttEventEnvelope, MessageReceiveContext, CancellationToken, ValueTask> dispatch,
      CancellationToken ct)
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
      ArgumentException.ThrowIfNullOrWhiteSpace(topicFilter);

      var trimmedFilter = topicFilter.TrimStart('/');

      if (string.IsNullOrWhiteSpace(trimmedFilter) || ContainsControlOrNull(trimmedFilter.AsSpan()))
      {
         throw new ArgumentException("Topic filter must be a valid MQTT topic filter.", nameof(topicFilter));
      }

      var fullFilter = _eventsTopicPrefix + trimmedFilter;
      var token = await _client.SubscribeTopicAsync(
         fullFilter,
         (context, innerCt) => HandleIncomingAsync(context, dispatch, innerCt),
         _options.QualityOfService,
         ct).ConfigureAwait(false);

      var handle = new MqttSubscriptionHandle(token, RemoveSubscription);
      var shouldDispose = false;

      lock (_subsLock)
      {
         if (Volatile.Read(ref _disposed) != 0)
         {
            shouldDispose = true;
         }
         else
         {
            _subscriptions.Add(handle);
         }
      }

      if (shouldDispose)
      {
         await handle.DisposeAsync().ConfigureAwait(false);
         throw new ObjectDisposedException(nameof(MqttEventSubscriber));
      }

      return handle;
   }

   private async ValueTask HandleIncomingAsync(
      MessageReceiveContext context,
      Func<MqttEventEnvelope, MessageReceiveContext, CancellationToken, ValueTask> dispatch,
      CancellationToken ct)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      var message = context.Message;

      if (_hmacKey is not null && !VerifyIncomingSignature(context))
      {
         return;
      }

      MqttPipelineSignature.TryGetUserPropertyString(message.UserProperties, MqttPipelineHeaders.NodeUtf8, out var originNode);

      if (_options.IgnoreOwnNodeEvents
         && !string.IsNullOrEmpty(originNode)
         && string.Equals(originNode, _options.NodeId, StringComparison.Ordinal))
      {
         return;
      }

      MqttPipelineSignature.TryGetUserPropertyString(message.UserProperties, MqttPipelineHeaders.CorrelationIdUtf8, out var correlationId);
      MqttPipelineSignature.TryGetUserPropertyString(message.UserProperties, MqttPipelineHeaders.TenantIdUtf8, out var tenantId);
      MqttPipelineSignature.TryGetUserPropertyString(message.UserProperties, MqttPipelineHeaders.UserIdUtf8, out var userId);
      MqttPipelineSignature.TryGetUserPropertyString(message.UserProperties, MqttPipelineHeaders.LanguageUtf8, out var language);
      MqttPipelineSignature.TryGetUserPropertyString(message.UserProperties, MqttPipelineHeaders.EventTypeUtf8, out var eventType);

      var relativeTopic = message.Topic.StartsWith(_eventsTopicPrefix, StringComparison.Ordinal)
         ? message.Topic[_eventsTopicPrefix.Length..]
         : message.Topic;

      var envelope = new MqttEventEnvelope(
         relativeTopic,
         message.Topic,
         originNode,
         correlationId,
         tenantId,
         userId,
         language,
         eventType);

      await dispatch(envelope, context, ct).ConfigureAwait(false);
   }

   private bool VerifyIncomingSignature(MessageReceiveContext context)
   {
      var message = context.Message;

      if (!MqttPipelineSignature.TryGetUserPropertyValue(
         message.UserProperties,
         _signatureHeaderUtf8,
         out var candidateSig,
         out var isDuplicate))
      {
         Reject(
            context,
            message.Topic,
            PubAckReasonCode.NotAuthorized,
            isDuplicate ? "Duplicate HMAC signature header." : "Missing required HMAC signature header.");

         return false;
      }

      bool valid;

      lock (_keyLock)
      {
         if (Volatile.Read(ref _disposed) != 0 || _hmacKey is null)
         {
            return false;
         }

         valid = MqttPipelineSignature.VerifySignature(
            message.Topic.AsSpan(),
            message.Payload.Span,
            candidateSig.Span,
            _hmacKey);
      }

      if (!valid)
      {
         Reject(
            context,
            message.Topic,
            PubAckReasonCode.NotAuthorized,
            "Invalid HMAC-SHA256 signature on incoming pipeline event.");

         return false;
      }

      return true;
   }

   private void Reject(MessageReceiveContext context, string topic, PubAckReasonCode reasonCode, string detail)
   {
      Interlocked.Increment(ref _totalRejected);
      context.ReasonCode = reasonCode;
      _options.OnRejectedMessage?.Invoke(topic, detail);
   }

   private void RemoveSubscription(MqttSubscriptionHandle handle)
   {
      lock (_subsLock)
      {
         _subscriptions.Remove(handle);
      }
   }

   private static bool ContainsControlOrNull(ReadOnlySpan<char> value)
   {
      for (var i = 0; i < value.Length; i++)
      {
         if (value[i] == '\0' || char.IsControl(value[i]))
         {
            return true;
         }
      }

      return false;
   }
}
