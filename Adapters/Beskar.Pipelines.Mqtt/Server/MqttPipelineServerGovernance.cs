using System.Text;
using Beskar.Mqtt.Common.Matching;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Mqtt.Server.Contexts;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Security;

namespace Beskar.Pipelines.Mqtt.Server;

/// <summary>
/// Broker-side MQTT interceptor enforcing canonical topic-, payload-, and header-bound HMAC-SHA256 signatures
/// on pipeline events and token revocations before messages can be fanned out or retained.
/// </summary>
public sealed class MqttPipelineServerGovernance : IDisposable
{
   private readonly string _topicFilter;
   private readonly MqttKeyRing _keyRing;
   private readonly byte[] _signatureHeaderUtf8;
   private readonly int _maxPayloadBytes;

   private readonly IDisposable _registration;

   private long _totalAllowed;
   private long _totalBlocked;
   private int _disposed;

   /// <summary>Attaches broker-side HMAC verification to all topics under <paramref name="topicPrefix"/>.</summary>
   public MqttPipelineServerGovernance(
      MqttServer server,
      string hmacSecret,
      string topicPrefix = "beskar/pipelines",
      string signatureHeaderName = "x-beskar-signature")
      : this(
         server,
         MqttKeyRing.CreateRequired(hmacSecret, previousHmacSecrets: null, nameof(hmacSecret)),
         topicPrefix,
         signatureHeaderName,
         maxPayloadBytes: 1_048_576)
   {
   }

   /// <summary>Attaches broker-side HMAC verification with zero-downtime key rotation to all topics under <paramref name="topicPrefix"/>.</summary>
   public MqttPipelineServerGovernance(
      MqttServer server,
      string hmacSecret,
      IReadOnlyList<string> previousHmacSecrets,
      string topicPrefix = "beskar/pipelines",
      string signatureHeaderName = "x-beskar-signature",
      int maxPayloadBytes = 1_048_576)
      : this(
         server,
         MqttKeyRing.CreateRequired(hmacSecret, previousHmacSecrets, nameof(hmacSecret)),
         topicPrefix,
         signatureHeaderName,
         maxPayloadBytes)
   {
   }

   /// <summary>Attaches broker-side HMAC verification configured from <paramref name="options"/>.</summary>
   public MqttPipelineServerGovernance(MqttServer server, MqttPipelineOptions options)
      : this(
         server,
         MqttKeyRing.CreateRequired(options, nameof(options)),
         options.TopicPrefix,
         options.SignatureHeaderName,
         options.MaxPayloadBytes)
   {
   }

   private MqttPipelineServerGovernance(
      MqttServer server,
      MqttKeyRing keyRing,
      string topicPrefix,
      string signatureHeaderName,
      int maxPayloadBytes)
   {
      ArgumentNullException.ThrowIfNull(server);
      ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPayloadBytes);

      var prefix = MqttPipelineSignature.NormalizePrefix(topicPrefix, nameof(topicPrefix));
      _topicFilter = $"{prefix}/#";
      _keyRing = keyRing;
      _maxPayloadBytes = maxPayloadBytes;

      var headerName = string.IsNullOrWhiteSpace(signatureHeaderName)
         ? "x-beskar-signature"
         : signatureHeaderName;

      _signatureHeaderUtf8 = Encoding.UTF8.GetBytes(headerName);
      _registration = server.Events.OnPublishIntercept.Add(HandleInterceptAsync);
   }

   /// <summary>Total pipeline publications permitted by broker governance.</summary>
   public long TotalAllowed => Volatile.Read(ref _totalAllowed);

   /// <summary>Total unsigned, duplicate-signed, oversized, or tampered publications blocked by broker governance.</summary>
   public long TotalBlocked => Volatile.Read(ref _totalBlocked);

   /// <inheritdoc />
   public void Dispose()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      _registration.Dispose();
      _keyRing.Dispose();
   }

   private ValueTask HandleInterceptAsync(MqttPublishInterceptContext context, CancellationToken ct)
   {
      if (context.IsBlocked)
      {
         return ValueTask.CompletedTask;
      }

      var msg = context.PublishMessage;

      if (!MqttTopicMatcher.IsMatch(_topicFilter.AsSpan(), msg.Topic.AsSpan()))
      {
         return ValueTask.CompletedTask;
      }

      if (msg.Payload.Length > _maxPayloadBytes)
      {
         Interlocked.Increment(ref _totalBlocked);
         context.Block((byte)PubAckReasonCode.QuotaExceeded);
         return ValueTask.CompletedTask;
      }

      if (!MqttPipelineSignature.TryGetUserPropertyValue(msg.UserProperties, _signatureHeaderUtf8, out var sig, out _))
      {
         Interlocked.Increment(ref _totalBlocked);
         context.Block((byte)PubAckReasonCode.NotAuthorized);
         return ValueTask.CompletedTask;
      }

      var valid = _keyRing.TryVerifySignature(
         msg.Topic.AsSpan(),
         msg.Payload.Span,
         msg.UserProperties,
         _signatureHeaderUtf8,
         sig.Span,
         out _);

      if (!valid)
      {
         Interlocked.Increment(ref _totalBlocked);
         context.Block((byte)PubAckReasonCode.NotAuthorized);
         return ValueTask.CompletedTask;
      }

      Interlocked.Increment(ref _totalAllowed);
      return ValueTask.CompletedTask;
   }
}
