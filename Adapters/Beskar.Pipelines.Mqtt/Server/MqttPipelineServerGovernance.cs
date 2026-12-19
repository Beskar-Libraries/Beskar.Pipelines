using System.Security.Cryptography;
using System.Text;
using Beskar.Mqtt.Common.Matching;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Mqtt.Server.Contexts;
using Beskar.Pipelines.Mqtt.Security;

namespace Beskar.Pipelines.Mqtt.Server;

/// <summary>
/// Broker-side MQTT interceptor enforcing topic-bound HMAC-SHA256 signatures on pipeline events and token revocations
/// before messages can be fanned out or retained.
/// </summary>
public sealed class MqttPipelineServerGovernance : IDisposable
{
   private readonly string _topicFilter;
   private readonly byte[] _hmacKey;
   private readonly byte[] _signatureHeaderUtf8;

   private readonly IDisposable _registration;
   private readonly Lock _keyLock = new();

   private long _totalAllowed;
   private long _totalBlocked;
   private int _disposed;

   /// <summary>Attaches broker-side HMAC verification to all topics under <paramref name="topicPrefix"/>.</summary>
   public MqttPipelineServerGovernance(
      MqttServer server,
      string hmacSecret,
      string topicPrefix = "beskar/pipelines",
      string signatureHeaderName = "x-beskar-signature")
   {
      ArgumentNullException.ThrowIfNull(server);
      ArgumentException.ThrowIfNullOrWhiteSpace(hmacSecret);

      var prefix = MqttPipelineSignature.NormalizePrefix(topicPrefix, nameof(topicPrefix));
      _topicFilter = $"{prefix}/#";
      _hmacKey = Encoding.UTF8.GetBytes(hmacSecret);

      var headerName = string.IsNullOrWhiteSpace(signatureHeaderName)
         ? "x-beskar-signature"
         : signatureHeaderName;

      _signatureHeaderUtf8 = Encoding.UTF8.GetBytes(headerName);
      _registration = server.Events.OnPublishIntercept.Add(HandleInterceptAsync);
   }

   /// <summary>Total pipeline publications permitted by broker governance.</summary>
   public long TotalAllowed => Volatile.Read(ref _totalAllowed);

   /// <summary>Total unsigned, duplicate-signed, or tampered publications blocked by broker governance.</summary>
   public long TotalBlocked => Volatile.Read(ref _totalBlocked);

   /// <inheritdoc />
   public void Dispose()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      _registration.Dispose();

      lock (_keyLock)
      {
         CryptographicOperations.ZeroMemory(_hmacKey);
      }
   }

   private ValueTask HandleInterceptAsync(MqttPublishInterceptContext context, CancellationToken ct)
   {
      if (context.IsBlocked || Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.CompletedTask;
      }

      var msg = context.PublishMessage;

      if (!MqttTopicMatcher.IsMatch(_topicFilter.AsSpan(), msg.Topic.AsSpan()))
      {
         return ValueTask.CompletedTask;
      }

      if (!MqttPipelineSignature.TryGetUserPropertyValue(msg.UserProperties, _signatureHeaderUtf8, out var sig, out _))
      {
         Interlocked.Increment(ref _totalBlocked);
         context.Block((byte)PubAckReasonCode.NotAuthorized);
         return ValueTask.CompletedTask;
      }

      bool valid;

      lock (_keyLock)
      {
         if (Volatile.Read(ref _disposed) != 0)
         {
            return ValueTask.CompletedTask;
         }

         valid = MqttPipelineSignature.VerifySignature(msg.Topic.AsSpan(), msg.Payload.Span, sig.Span, _hmacKey);
      }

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
