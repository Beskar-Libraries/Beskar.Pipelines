using System.Buffers.Text;
using System.Text;
using Beskar.Mqtt.Common.Matching;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Protocol.Models;
using Beskar.Mqtt.Server;
using Beskar.Mqtt.Server.Contexts;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Revocation;
using Beskar.Pipelines.Mqtt.Security;

namespace Beskar.Pipelines.Mqtt.Server;

/// <summary>
/// Broker-side MQTT interceptor enforcing canonical <c>beskar-mqtt-v3</c> HMAC-SHA256 signatures,
/// retention invariants, revocation TTL coherence, and event replay windows before messages can be fanned out or retained.
/// </summary>
public sealed class MqttPipelineServerGovernance : IDisposable
{
   private readonly string _topicFilter;
   private readonly string _eventsTopicPrefix;
   private readonly string _revocationsTopicPrefix;
   private readonly MqttKeyRing _keyRing;
   private readonly byte[] _signatureHeaderUtf8;
   private readonly int _maxPayloadBytes;
   private readonly TimeProvider _timeProvider;
   private readonly long _maxEventAgeSeconds;
   private readonly long _maxClockSkewSeconds;
   private readonly bool _requireEventReplayHeaders;
   private readonly long _maxRevocationLifetimeSeconds;

   private readonly IDisposable _registration;

   private long _totalAllowed;
   private long _totalBlocked;
   private int _disposed;

   /// <summary>Attaches broker-side HMAC verification and protocol governance to all topics under <paramref name="topicPrefix"/>.</summary>
   public MqttPipelineServerGovernance(
      MqttServer server,
      string hmacSecret,
      string topicPrefix = "beskar/pipelines",
      string signatureHeaderName = "x-beskar-signature",
      TimeProvider? timeProvider = null)
      : this(
         server,
         MqttKeyRing.CreateRequired(hmacSecret, previousHmacSecrets: null, nameof(hmacSecret)),
         topicPrefix,
         signatureHeaderName,
         maxPayloadBytes: 1_048_576,
         maxEventAge: TimeSpan.FromMinutes(5),
         maxClockSkew: TimeSpan.FromSeconds(30),
         requireEventReplayHeaders: true,
         maxRevocationLifetime: TimeSpan.FromDays(30),
         timeProvider: timeProvider)
   {
   }

   /// <summary>Attaches broker-side HMAC verification with zero-downtime key rotation and protocol governance to all topics under <paramref name="topicPrefix"/>.</summary>
   public MqttPipelineServerGovernance(
      MqttServer server,
      string hmacSecret,
      IReadOnlyList<string> previousHmacSecrets,
      string topicPrefix = "beskar/pipelines",
      string signatureHeaderName = "x-beskar-signature",
      int maxPayloadBytes = 1_048_576,
      TimeProvider? timeProvider = null)
      : this(
         server,
         MqttKeyRing.CreateRequired(hmacSecret, previousHmacSecrets, nameof(hmacSecret)),
         topicPrefix,
         signatureHeaderName,
         maxPayloadBytes,
         maxEventAge: TimeSpan.FromMinutes(5),
         maxClockSkew: TimeSpan.FromSeconds(30),
         requireEventReplayHeaders: true,
         maxRevocationLifetime: TimeSpan.FromDays(30),
         timeProvider: timeProvider)
   {
   }

   /// <summary>Attaches broker-side HMAC verification and protocol governance configured from <paramref name="options"/>.</summary>
   public MqttPipelineServerGovernance(
      MqttServer server,
      MqttPipelineOptions options,
      TimeProvider? timeProvider = null)
      : this(
         server,
         MqttKeyRing.CreateRequired(options, nameof(options)),
         options.TopicPrefix,
         options.SignatureHeaderName,
         options.MaxPayloadBytes,
         options.MaxEventAge,
         options.MaxClockSkew,
         options.RequireEventReplayHeaders,
         options.MaxRevocationLifetime,
         timeProvider)
   {
   }

   private MqttPipelineServerGovernance(
      MqttServer server,
      MqttKeyRing keyRing,
      string topicPrefix,
      string signatureHeaderName,
      int maxPayloadBytes,
      TimeSpan maxEventAge,
      TimeSpan maxClockSkew,
      bool requireEventReplayHeaders,
      TimeSpan maxRevocationLifetime,
      TimeProvider? timeProvider)
   {
      try
      {
         ArgumentNullException.ThrowIfNull(server);
         ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPayloadBytes);

         if (maxEventAge < TimeSpan.Zero)
         {
            throw new ArgumentOutOfRangeException(nameof(maxEventAge), "MaxEventAge cannot be negative.");
         }

         if (maxClockSkew < TimeSpan.Zero)
         {
            throw new ArgumentOutOfRangeException(nameof(maxClockSkew), "MaxClockSkew cannot be negative.");
         }

         var prefix = MqttPipelineSignature.NormalizePrefix(topicPrefix, nameof(topicPrefix));
         var headerName = MqttPipelineSignature.NormalizeSignatureHeaderName(signatureHeaderName, nameof(signatureHeaderName));

         _topicFilter = $"{prefix}/#";
         _eventsTopicPrefix = $"{prefix}/events/";
         _revocationsTopicPrefix = $"{prefix}/revocations/";
         _keyRing = keyRing;
         _maxPayloadBytes = maxPayloadBytes;
         _timeProvider = timeProvider ?? TimeProvider.System;
         _maxEventAgeSeconds = (long)maxEventAge.TotalSeconds;
         _maxClockSkewSeconds = (long)maxClockSkew.TotalSeconds;
         _requireEventReplayHeaders = requireEventReplayHeaders;

         var rawLifetimeSeconds = (long)maxRevocationLifetime.TotalSeconds;
         _maxRevocationLifetimeSeconds = Math.Clamp(rawLifetimeSeconds > 0 ? rawLifetimeSeconds : 2_592_000L, 60L, uint.MaxValue);

         _signatureHeaderUtf8 = Encoding.UTF8.GetBytes(headerName);
         _registration = server.Events.OnPublishIntercept.Add(HandleInterceptAsync);
      }
      catch
      {
         keyRing.Dispose();
         throw;
      }
   }

   /// <summary>Total pipeline publications permitted by broker governance.</summary>
   public long TotalAllowed => Volatile.Read(ref _totalAllowed);

   /// <summary>Total unsigned, duplicate-signed, oversized, tampered, or policy-violating publications blocked by broker governance.</summary>
   public long TotalBlocked => Volatile.Read(ref _totalBlocked);

   /// <inheritdoc />
   public void Dispose()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      try
      {
         _registration.Dispose();
      }
      finally
      {
         _keyRing.Dispose();
      }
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

      if (Volatile.Read(ref _disposed) != 0)
      {
         context.Block((byte)PubAckReasonCode.UnspecifiedError);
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
         out var isDisposed);

      if (isDisposed)
      {
         context.Block((byte)PubAckReasonCode.UnspecifiedError);
         return ValueTask.CompletedTask;
      }

      if (!valid || !ValidateProtocolInvariants(msg))
      {
         Interlocked.Increment(ref _totalBlocked);
         context.Block((byte)PubAckReasonCode.NotAuthorized);
         return ValueTask.CompletedTask;
      }

      Interlocked.Increment(ref _totalAllowed);
      return ValueTask.CompletedTask;
   }

   private bool ValidateProtocolInvariants(MqttPublishMessage msg)
   {
      if (msg.Topic.StartsWith(_eventsTopicPrefix, StringComparison.Ordinal))
      {
         return ValidateEventInvariants(msg);
      }

      if (msg.Topic.StartsWith(_revocationsTopicPrefix, StringComparison.Ordinal))
      {
         return ValidateRevocationInvariants(msg);
      }

      return ValidateOptionalRetainHeader(msg);
   }

   private bool ValidateEventInvariants(MqttPublishMessage msg)
   {
      if (msg.Retain)
      {
         return false;
      }

      if (MqttPipelineSignature.TryGetUserPropertyValue(msg.UserProperties, MqttPipelineHeaders.RetainUtf8, out var retainRaw, out var duplicateRetain))
      {
         if (!retainRaw.Span.SequenceEqual(MqttPipelineHeaders.RetainFalseUtf8))
         {
            return false;
         }
      }
      else if (duplicateRetain)
      {
         return false;
      }

      if (_maxEventAgeSeconds <= 0)
      {
         return true;
      }

      var hasTs = MqttPipelineSignature.TryGetUserPropertyValue(
         msg.UserProperties,
         MqttPipelineHeaders.TimestampUtf8,
         out var tsRaw,
         out var duplicateTs);

      if (duplicateTs)
      {
         return false;
      }

      if (!hasTs)
      {
         return !_requireEventReplayHeaders;
      }

      if (!Utf8Parser.TryParse(tsRaw.Span, out long eventTsUnix, out var consumed) || consumed != tsRaw.Length)
      {
         return false;
      }

      var nowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
      return eventTsUnix >= nowUnix - _maxEventAgeSeconds
         && eventTsUnix <= nowUnix + _maxClockSkewSeconds;
   }

   private bool ValidateRevocationInvariants(MqttPublishMessage msg)
   {
      var topicSegment = msg.Topic[_revocationsTopicPrefix.Length..];

      if (string.IsNullOrWhiteSpace(topicSegment) || msg.Payload.IsEmpty)
      {
         return false;
      }

      if (!MqttPipelineSignature.TryGetUserPropertyValue(msg.UserProperties, MqttPipelineHeaders.RetainUtf8, out var retainRaw, out var duplicateRetain)
         || duplicateRetain)
      {
         return false;
      }

      var signedRetainTrue = retainRaw.Span.SequenceEqual(MqttPipelineHeaders.RetainTrueUtf8);
      var signedRetainFalse = !signedRetainTrue && retainRaw.Span.SequenceEqual(MqttPipelineHeaders.RetainFalseUtf8);

      if ((!signedRetainTrue && !signedRetainFalse) || msg.Retain != signedRetainTrue)
      {
         return false;
      }

      if (!MqttPipelineSignature.TryGetUserPropertyValue(msg.UserProperties, MqttPipelineHeaders.ExpiryIntervalUtf8, out var ttlRaw, out var duplicateTtl)
         || duplicateTtl
         || !Utf8Parser.TryParse(ttlRaw.Span, out uint signedTtl, out var consumed)
         || consumed != ttlRaw.Length
         || signedTtl == 0
         || signedTtl > _maxRevocationLifetimeSeconds)
      {
         return false;
      }

      if (msg.MessageExpiryInterval != signedTtl)
      {
         return false;
      }

      if (!MqttTokenRevocationSync.TryParseRevocationPayload(msg.Payload.Span, out var tokenId, out var expiresAtUnix)
         || string.IsNullOrWhiteSpace(tokenId)
         || !string.Equals(topicSegment, MqttTokenRevocationSync.EncodeTopicSegment(tokenId), StringComparison.Ordinal))
      {
         return false;
      }

      var nowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
      var remainingSeconds = expiresAtUnix - nowUnix;

      if (remainingSeconds <= 0)
      {
         return false;
      }

      var minExpectedTtl = Math.Max(1L, remainingSeconds - _maxClockSkewSeconds);
      var maxExpectedTtl = remainingSeconds + _maxClockSkewSeconds;

      return signedTtl >= minExpectedTtl && signedTtl <= maxExpectedTtl;
   }

   private static bool ValidateOptionalRetainHeader(MqttPublishMessage msg)
   {
      if (!MqttPipelineSignature.TryGetUserPropertyValue(msg.UserProperties, MqttPipelineHeaders.RetainUtf8, out var retainRaw, out var duplicateRetain))
      {
         return !duplicateRetain;
      }

      if (retainRaw.Span.SequenceEqual(MqttPipelineHeaders.RetainTrueUtf8))
      {
         return msg.Retain;
      }

      if (retainRaw.Span.SequenceEqual(MqttPipelineHeaders.RetainFalseUtf8))
      {
         return !msg.Retain;
      }

      return false;
   }
}
