using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Beskar.Mqtt.Common.Handlers.Contexts;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Protocol.Models;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Security;
using Beskar.Pipelines.Mqtt.Serialization;

namespace Beskar.Pipelines.Mqtt.Bridge;

/// <summary>
/// Subscribes to distributed pipeline events over MQTT v5.0 with optional canonical HMAC-SHA256 verification,
/// replay protection, self-echo filtering, envelope extraction, and reflection-free deserialization.
/// </summary>
public sealed class MqttEventSubscriber : IAsyncDisposable, IDisposable
{
   private const int MaxMetadataChars = 2048;
   private const int MaxNonceBytes = 128;

   private readonly IMqttClient _client;
   private readonly IMqttEventSerializer _serializer;
   private readonly MqttPipelineOptions _options;
   private readonly TimeProvider _timeProvider;
   private readonly string _eventsTopicPrefix;
   private readonly byte[] _signatureHeaderUtf8;
   private readonly MqttKeyRing? _keyRing;
   private readonly int _maxPayloadBytes;
   private readonly long _maxEventAgeSeconds;
   private readonly long _maxClockSkewSeconds;
   private readonly MqttEventNonceCache? _nonceCache;
   private readonly Lock _subsLock = new();
   private readonly HashSet<MqttSubscriptionHandle> _subscriptions = [];

   private long _nextSubscriptionId;
   private long _totalReceived;
   private long _totalRejected;
   private int _disposed;

   /// <summary>Initializes a new <see cref="MqttEventSubscriber"/>.</summary>
   public MqttEventSubscriber(
      IMqttClient client,
      IMqttEventSerializer serializer,
      MqttPipelineOptions? options = null,
      TimeProvider? timeProvider = null)
   {
      ArgumentNullException.ThrowIfNull(client);
      ArgumentNullException.ThrowIfNull(serializer);

      _client = client;
      _serializer = serializer;
      _options = options ?? new MqttPipelineOptions();
      _timeProvider = timeProvider ?? TimeProvider.System;

      ArgumentException.ThrowIfNullOrWhiteSpace(_options.NodeId);

      if (MqttPipelineSignature.ContainsControlOrNull(_options.NodeId.AsSpan()))
      {
         throw new ArgumentException("NodeId cannot contain control or null characters.", nameof(options));
      }

      ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.MaxPayloadBytes);

      if (_options.MaxEventAge < TimeSpan.Zero)
      {
         throw new ArgumentOutOfRangeException(nameof(options), "MaxEventAge cannot be negative.");
      }

      if (_options.MaxClockSkew < TimeSpan.Zero)
      {
         throw new ArgumentOutOfRangeException(nameof(options), "MaxClockSkew cannot be negative.");
      }

      var prefix = MqttPipelineSignature.NormalizePrefix(_options.TopicPrefix, nameof(options));
      _eventsTopicPrefix = $"{prefix}/events/";
      _maxPayloadBytes = _options.MaxPayloadBytes;
      _maxEventAgeSeconds = (long)_options.MaxEventAge.TotalSeconds;
      _maxClockSkewSeconds = (long)_options.MaxClockSkew.TotalSeconds;

      var headerName = MqttPipelineSignature.NormalizeSignatureHeaderName(_options.SignatureHeaderName, nameof(options));

      _signatureHeaderUtf8 = Encoding.UTF8.GetBytes(headerName);
      _keyRing = MqttKeyRing.CreateOptional(_options, nameof(options));

      if (_keyRing is not null && _maxEventAgeSeconds > 0 && _options.MaxTrackedEventNonces > 0)
      {
         _nonceCache = new MqttEventNonceCache(_options.MaxTrackedEventNonces, _timeProvider);
      }
   }

   /// <summary>Total verified incoming distributed events delivered to handlers.</summary>
   public long TotalReceived => Volatile.Read(ref _totalReceived);

   /// <summary>Total incoming messages rejected due to invalid HMAC signature, replay violation, oversized payload, or malformed payload.</summary>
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
            if (context.Message.Payload.IsEmpty)
            {
               Reject(context, context.Message.Topic, PubAckReasonCode.PayloadFormatInvalid, "Event payload cannot be empty.");
               return;
            }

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
            catch (FormatException)
            {
               Reject(context, context.Message.Topic, PubAckReasonCode.PayloadFormatInvalid, "Malformed event payload format.");
               return;
            }
            catch (InvalidDataException)
            {
               Reject(context, context.Message.Topic, PubAckReasonCode.PayloadFormatInvalid, "Malformed event payload data.");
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
   {
      var disposeTask = DisposeAsync();

      if (!disposeTask.IsCompletedSuccessfully)
      {
         disposeTask.AsTask().GetAwaiter().GetResult();
      }
   }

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

      try
      {
         List<Exception>? exceptions = null;

         for (var i = 0; i < active.Length; i++)
         {
            try
            {
               await active[i].DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
               exceptions ??= [];
               exceptions.Add(ex);
            }
         }

         if (exceptions is { Count: 1 })
         {
            throw exceptions[0];
         }

         if (exceptions is { Count: > 1 })
         {
            throw new AggregateException(exceptions);
         }
      }
      finally
      {
         _keyRing?.Dispose();
         _nonceCache?.Clear();
      }
   }

   private async ValueTask<IAsyncDisposable> SubscribeCoreAsync(
      string topicFilter,
      Func<MqttEventEnvelope, MessageReceiveContext, CancellationToken, ValueTask> dispatch,
      CancellationToken ct)
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
      ArgumentException.ThrowIfNullOrWhiteSpace(topicFilter);

      var trimmedFilter = topicFilter.Trim('/');

      if (string.IsNullOrWhiteSpace(trimmedFilter)
         || !MqttPipelineSignature.IsValidTopicFilter(trimmedFilter.AsSpan()))
      {
         throw new ArgumentException("Topic filter must be a valid MQTT v5.0 topic filter.", nameof(topicFilter));
      }

      var fullFilter = _eventsTopicPrefix + trimmedFilter;
      var subscriptionId = Interlocked.Increment(ref _nextSubscriptionId);
      var token = await _client.SubscribeTopicAsync(
         fullFilter,
         (context, innerCt) => HandleIncomingAsync(subscriptionId, context, dispatch, innerCt),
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
      long subscriptionId,
      MessageReceiveContext context,
      Func<MqttEventEnvelope, MessageReceiveContext, CancellationToken, ValueTask> dispatch,
      CancellationToken ct)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         context.ReasonCode = PubAckReasonCode.UnspecifiedError;
         return;
      }

      var message = context.Message;

      if (message.Payload.Length > _maxPayloadBytes)
      {
         Reject(context, message.Topic, PubAckReasonCode.QuotaExceeded, "Incoming event payload exceeds MaxPayloadBytes.");
         return;
      }

      if (message.Retain)
      {
         Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Incoming distributed event cannot be retained.");
         return;
      }

      if (MqttPipelineSignature.TryGetUserPropertyValue(message.UserProperties, MqttPipelineHeaders.RetainUtf8, out var retainRaw, out var duplicateRetain))
      {
         if (!retainRaw.Span.SequenceEqual(MqttPipelineHeaders.RetainFalseUtf8))
         {
            Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Invalid event retain metadata header (pipeline.retain).");
            return;
         }
      }
      else if (duplicateRetain)
      {
         Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Duplicate event retain metadata header (pipeline.retain).");
         return;
      }

      if (_keyRing is not null && !VerifyIncomingSignature(context))
      {
         return;
      }

      MqttPipelineSignature.TryGetValidatedUserPropertyString(
         message.UserProperties,
         MqttPipelineHeaders.NodeUtf8,
         MaxMetadataChars,
         out var originNode,
         out var invalidOriginNode);

      if (invalidOriginNode)
      {
         Reject(context, message.Topic, PubAckReasonCode.PayloadFormatInvalid, "Malformed pipeline.node metadata header.");
         return;
      }

      if (_options.IgnoreOwnNodeEvents
         && !string.IsNullOrEmpty(originNode)
         && string.Equals(originNode, _options.NodeId, StringComparison.Ordinal))
      {
         return;
      }

      if (!TryExtractMetadata(message, out var correlationId, out var tenantId, out var userId, out var language, out var eventType))
      {
         Reject(context, message.Topic, PubAckReasonCode.PayloadFormatInvalid, "Malformed or oversized event metadata header.");
         return;
      }

      string? trackedNonceKey = null;
      var trackedNonceExpiresAtUnix = 0L;

      if (_keyRing is not null && !VerifyReplayProtection(subscriptionId, context, originNode, out trackedNonceKey, out trackedNonceExpiresAtUnix))
      {
         return;
      }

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

      try
      {
         await dispatch(envelope, context, ct).ConfigureAwait(false);
      }
      catch
      {
         if (trackedNonceKey is not null)
         {
            _nonceCache?.Remove(trackedNonceKey, trackedNonceExpiresAtUnix);
         }

         throw;
      }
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

      var valid = _keyRing!.TryVerifySignature(
         message.Topic.AsSpan(),
         message.Payload.Span,
         message.UserProperties,
         _signatureHeaderUtf8,
         candidateSig.Span,
         out var isDisposed);

      if (isDisposed)
      {
         context.ReasonCode = PubAckReasonCode.UnspecifiedError;
         return false;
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

   private bool VerifyReplayProtection(
      long subscriptionId,
      MessageReceiveContext context,
      string? originNode,
      out string? trackedNonceKey,
      out long trackedNonceExpiresAtUnix)
   {
      trackedNonceKey = null;
      trackedNonceExpiresAtUnix = 0;

      if (_maxEventAgeSeconds <= 0)
      {
         return true;
      }

      var message = context.Message;
      var nowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
      var hasTimestamp = MqttPipelineSignature.TryGetUserPropertyValue(
         message.UserProperties,
         MqttPipelineHeaders.TimestampUtf8,
         out var tsRaw,
         out var duplicateTs);

      if (duplicateTs)
      {
         Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Duplicate event timestamp header (pipeline.ts).");
         return false;
      }

      long eventTimestampUnix = nowUnix;

      if (!hasTimestamp)
      {
         if (_options.RequireEventReplayHeaders)
         {
            Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Missing required event timestamp header (pipeline.ts).");
            return false;
         }
      }
      else
      {
         if (!Utf8Parser.TryParse(tsRaw.Span, out eventTimestampUnix, out var consumed) || consumed != tsRaw.Length)
         {
            Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Invalid event timestamp header (pipeline.ts).");
            return false;
         }

         if (eventTimestampUnix < nowUnix - _maxEventAgeSeconds || eventTimestampUnix > nowUnix + _maxClockSkewSeconds)
         {
            Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Event timestamp is outside the allowed replay window.");
            return false;
         }
      }

      var hasNonce = MqttPipelineSignature.TryGetUserPropertyValue(
         message.UserProperties,
         MqttPipelineHeaders.NonceUtf8,
         out var nonceRaw,
         out var duplicateNonce);

      if (duplicateNonce)
      {
         Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Duplicate event nonce header (pipeline.nonce).");
         return false;
      }

      if (!hasNonce)
      {
         if (_options.RequireEventReplayHeaders && _nonceCache is not null)
         {
            Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Missing required event nonce header (pipeline.nonce).");
            return false;
         }

         return true;
      }

      if (!MqttPipelineSignature.IsValidPrintableAsciiToken(nonceRaw.Span, MaxNonceBytes))
      {
         Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Invalid event nonce header (pipeline.nonce).");
         return false;
      }

      if (_nonceCache is not null)
      {
         var nonceText = Encoding.ASCII.GetString(nonceRaw.Span);
         var scopedKey = string.IsNullOrEmpty(originNode)
            ? string.Create(CultureInfo.InvariantCulture, $"{subscriptionId}:0:|{nonceText}")
            : string.Create(CultureInfo.InvariantCulture, $"{subscriptionId}:{originNode.Length}:{originNode}|{nonceText}");

         var expiresAtUnix = eventTimestampUnix + _maxEventAgeSeconds + _maxClockSkewSeconds + 1L;

         if (!_nonceCache.TryTrack(scopedKey, expiresAtUnix))
         {
            Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Replayed or saturated event nonce (pipeline.nonce).");
            return false;
         }

         trackedNonceKey = scopedKey;
         trackedNonceExpiresAtUnix = expiresAtUnix;
      }

      return true;
   }

   private static bool TryExtractMetadata(
      MqttPublishMessage message,
      out string? correlationId,
      out string? tenantId,
      out string? userId,
      out string? language,
      out string? eventType)
   {
      MqttPipelineSignature.TryGetValidatedUserPropertyString(
         message.UserProperties,
         MqttPipelineHeaders.CorrelationIdUtf8,
         MaxMetadataChars,
         out correlationId,
         out var invalidCorr);

      MqttPipelineSignature.TryGetValidatedUserPropertyString(
         message.UserProperties,
         MqttPipelineHeaders.TenantIdUtf8,
         MaxMetadataChars,
         out tenantId,
         out var invalidTenant);

      MqttPipelineSignature.TryGetValidatedUserPropertyString(
         message.UserProperties,
         MqttPipelineHeaders.UserIdUtf8,
         MaxMetadataChars,
         out userId,
         out var invalidUser);

      MqttPipelineSignature.TryGetValidatedUserPropertyString(
         message.UserProperties,
         MqttPipelineHeaders.LanguageUtf8,
         MaxMetadataChars,
         out language,
         out var invalidLanguage);

      MqttPipelineSignature.TryGetValidatedUserPropertyString(
         message.UserProperties,
         MqttPipelineHeaders.EventTypeUtf8,
         MaxMetadataChars,
         out eventType,
         out var invalidEventType);

      return !invalidCorr && !invalidTenant && !invalidUser && !invalidLanguage && !invalidEventType;
   }

   private void Reject(MessageReceiveContext context, string topic, PubAckReasonCode reasonCode, string detail)
   {
      Interlocked.Increment(ref _totalRejected);
      context.ReasonCode = reasonCode;

      try
      {
         _options.OnRejectedMessage?.Invoke(topic, detail);
      }
      catch
      {
         // ignored
      }
   }

   private void RemoveSubscription(MqttSubscriptionHandle handle)
   {
      lock (_subsLock)
      {
         _subscriptions.Remove(handle);
      }
   }
}
