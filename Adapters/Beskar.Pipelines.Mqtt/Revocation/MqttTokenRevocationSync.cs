using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Beskar.Memory.Owners;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Common.Handlers.Contexts;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Mqtt.Internal;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Security;

namespace Beskar.Pipelines.Mqtt.Revocation;

/// <summary>
/// Cluster-wide <see cref="ITokenRevocationStore"/> keeping token lookups local and zero-allocation
/// while broadcasting revocations across nodes via retained MQTT v5.0 messages with optional canonical HMAC-SHA256 signing.
/// </summary>
public sealed class MqttTokenRevocationSync : ITokenRevocationStore, IAsyncDisposable, IDisposable
{
   private static readonly long MaxDateTimeOffsetUnixSeconds = DateTimeOffset.MaxValue.ToUnixTimeSeconds();
   private static readonly long MaxRetryDelayTicks = TimeSpan.FromMinutes(5).Ticks;

   private readonly IMqttClient _client;
   private readonly ITokenRevocationStore _inner;
   private readonly TimeProvider _timeProvider;
   private readonly MqttPipelineOptions _options;
   private readonly string _revocationTopicPrefix;
   private readonly string _wildcardFilter;
   private readonly byte[] _nodeIdUtf8;
   private readonly byte[] _signatureHeaderUtf8;
   private readonly MqttKeyRing? _keyRing;
   private readonly int _maxPayloadBytes;

   private readonly long _maxRevocationLifetimeSeconds;
   private readonly int _maxPublishRetries;
   private readonly TimeSpan _retryBaseDelay;

   private readonly Channel<(string TokenId, long ExpiresAtUnix)> _outboundChannel;
   private readonly SemaphoreSlim _startGate = new(1, 1);
   private readonly Lock _stateLock = new();
   private readonly Lock _flushLock = new();
   private readonly CancellationTokenSource _disposeCts = new();

   private IAsyncDisposable? _subscription;
   private IDisposable? _connectedRegistration;
   private Task? _pumpTask;
   private TaskCompletionSource? _idleSignal;
   private int _pendingBackgroundPublishes;
   private int _started;
   private long _totalPublished;
   private long _totalApplied;
   private long _totalRejected;
   private long _totalPublishFailures;
   private int _disposed;

   /// <summary>Initializes a new <see cref="MqttTokenRevocationSync"/>.</summary>
   public MqttTokenRevocationSync(
      IMqttClient client,
      ITokenRevocationStore? innerStore = null,
      MqttPipelineOptions? options = null,
      TimeProvider? timeProvider = null)
   {
      ArgumentNullException.ThrowIfNull(client);

      _client = client;
      _timeProvider = timeProvider ?? TimeProvider.System;
      _inner = innerStore ?? new InMemoryTokenRevocationStore(_timeProvider);
      _options = options ?? new MqttPipelineOptions();

      ArgumentException.ThrowIfNullOrWhiteSpace(_options.NodeId);

      if (MqttPipelineSignature.ContainsControlOrNull(_options.NodeId.AsSpan()))
      {
         throw new ArgumentException("NodeId cannot contain control or null characters.", nameof(options));
      }

      ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_options.MaxPayloadBytes);

      var prefix = MqttPipelineSignature.NormalizePrefix(_options.TopicPrefix, nameof(options));
      _revocationTopicPrefix = $"{prefix}/revocations/";
      _wildcardFilter = $"{prefix}/revocations/#";
      _nodeIdUtf8 = Encoding.UTF8.GetBytes(_options.NodeId);
      _maxPayloadBytes = _options.MaxPayloadBytes;

      var headerName = MqttPipelineSignature.NormalizeSignatureHeaderName(_options.SignatureHeaderName, nameof(options));

      _signatureHeaderUtf8 = Encoding.UTF8.GetBytes(headerName);
      _keyRing = MqttKeyRing.CreateOptional(_options, nameof(options));

      var rawLifetimeSeconds = (long)_options.MaxRevocationLifetime.TotalSeconds;
      _maxRevocationLifetimeSeconds = Math.Clamp(rawLifetimeSeconds > 0 ? rawLifetimeSeconds : 2_592_000L, 60L, uint.MaxValue);
      _maxPublishRetries = Math.Max(0, _options.MaxRevocationPublishRetries);
      _retryBaseDelay = _options.RevocationRetryBaseDelay >= TimeSpan.Zero ? _options.RevocationRetryBaseDelay : TimeSpan.Zero;

      var capacity = Math.Max(16, _options.MaxPendingRevocationPublishes);
      _outboundChannel = Channel.CreateBounded<(string TokenId, long ExpiresAtUnix)>(
         new BoundedChannelOptions(capacity)
         {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
         });
   }

   /// <summary>Total revocation updates published to the MQTT broker.</summary>
   public long TotalPublished => Volatile.Read(ref _totalPublished);

   /// <summary>Total remote or hydrated retained revocations applied to the local store.</summary>
   public long TotalApplied => Volatile.Read(ref _totalApplied);

   /// <summary>Total incoming revocation messages rejected due to invalid signature, topic mismatch, oversized payload, or malformed payload.</summary>
   public long TotalRejected => Volatile.Read(ref _totalRejected);

   /// <summary>Total background revocation publish attempts that failed or were dropped.</summary>
   public long TotalPublishFailures => Volatile.Read(ref _totalPublishFailures);

   /// <summary>Subscribes to retained cluster revocation topics so active revocations hydrate immediately.</summary>
   public async ValueTask StartAsync(CancellationToken ct = default)
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      CancellationTokenSource? linkedCts = null;
      var acquired = false;

      try
      {
         try
         {
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
            await _startGate.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            acquired = true;
         }
         catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
         {
            throw new ObjectDisposedException(nameof(MqttTokenRevocationSync));
         }
         catch (OperationCanceledException) when (!ct.IsCancellationRequested && Volatile.Read(ref _disposed) != 0)
         {
            throw new ObjectDisposedException(nameof(MqttTokenRevocationSync));
         }

         ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

         lock (_stateLock)
         {
            if (_subscription is not null)
            {
               return;
            }
         }

         IAsyncDisposable token;

         try
         {
            token = await _client.SubscribeTopicAsync(
               _wildcardFilter,
               HandleIncomingRevocationAsync,
               _options.QualityOfService,
               linkedCts.Token).ConfigureAwait(false);
         }
         catch (Exception) when (!ct.IsCancellationRequested && Volatile.Read(ref _disposed) != 0)
         {
            throw new ObjectDisposedException(nameof(MqttTokenRevocationSync));
         }

         var shouldDisposeToken = false;

         lock (_stateLock)
         {
            if (Volatile.Read(ref _disposed) != 0)
            {
               shouldDisposeToken = true;
            }
            else
            {
               _subscription = token;
            }
         }

         if (shouldDisposeToken)
         {
            await token.DisposeAsync().ConfigureAwait(false);
            throw new ObjectDisposedException(nameof(MqttTokenRevocationSync));
         }

         EnsureConnectedHandlerRegistered();
         Volatile.Write(ref _started, 1);
      }
      finally
      {
         if (acquired)
         {
            _startGate.Release();
         }

         linkedCts?.Dispose();
      }
   }

   /// <summary>Replaces the revocation topic subscription so retained revocations re-hydrate cleanly after a broker restart or clean-session reconnect.</summary>
   public async ValueTask ResubscribeAsync(CancellationToken ct = default)
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      CancellationTokenSource? linkedCts = null;
      var acquired = false;

      try
      {
         try
         {
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
            await _startGate.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            acquired = true;
         }
         catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
         {
            throw new ObjectDisposedException(nameof(MqttTokenRevocationSync));
         }
         catch (OperationCanceledException) when (!ct.IsCancellationRequested && Volatile.Read(ref _disposed) != 0)
         {
            throw new ObjectDisposedException(nameof(MqttTokenRevocationSync));
         }

         ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

         IAsyncDisposable? oldSub;

         lock (_stateLock)
         {
            oldSub = _subscription;
            _subscription = null;
         }

         if (oldSub is not null)
         {
            try
            {
               await oldSub.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
               // ignored
            }
         }

         IAsyncDisposable token;

         try
         {
            token = await _client.SubscribeTopicAsync(
               _wildcardFilter,
               HandleIncomingRevocationAsync,
               _options.QualityOfService,
               linkedCts.Token).ConfigureAwait(false);
         }
         catch (Exception) when (!ct.IsCancellationRequested && Volatile.Read(ref _disposed) != 0)
         {
            throw new ObjectDisposedException(nameof(MqttTokenRevocationSync));
         }

         var shouldDisposeToken = false;

         lock (_stateLock)
         {
            if (Volatile.Read(ref _disposed) != 0)
            {
               shouldDisposeToken = true;
            }
            else
            {
               _subscription = token;
            }
         }

         if (shouldDisposeToken)
         {
            await token.DisposeAsync().ConfigureAwait(false);
            throw new ObjectDisposedException(nameof(MqttTokenRevocationSync));
         }

         EnsureConnectedHandlerRegistered();
         Volatile.Write(ref _started, 1);
      }
      finally
      {
         if (acquired)
         {
            _startGate.Release();
         }

         linkedCts?.Dispose();
      }
   }

   /// <inheritdoc />
   public bool IsRevoked(string tokenId)
      => _inner.IsRevoked(tokenId);

   /// <inheritdoc />
   public void Revoke(string tokenId, DateTimeOffset expiresAtUtc)
   {
      if (string.IsNullOrWhiteSpace(tokenId))
      {
         return;
      }

      _inner.Revoke(tokenId, expiresAtUtc);

      if (Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      var expUnix = ComputeExpiryUnixSeconds(expiresAtUtc);

      if (expUnix <= _timeProvider.GetUtcNow().ToUnixTimeSeconds())
      {
         return;
      }

      Interlocked.Increment(ref _pendingBackgroundPublishes);

      if (!_outboundChannel.Writer.TryWrite((tokenId, expUnix)))
      {
         DecrementPendingAndSignalIfIdle();

         if (Volatile.Read(ref _disposed) == 0)
         {
            Interlocked.Increment(ref _totalPublishFailures);
            InvokeBackgroundPublishError(
               tokenId,
               new InvalidOperationException("Outbound token revocation broadcast queue is full."));
         }

         return;
      }

      EnsurePumpStarted();
   }

   /// <summary>Immediately revokes <paramref name="tokenId"/> locally and awaits broker confirmation of the MQTT broadcast.</summary>
   public async ValueTask RevokeAndPublishAsync(
      string tokenId,
      DateTimeOffset expiresAtUtc,
      CancellationToken ct = default)
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

      if (string.IsNullOrWhiteSpace(tokenId))
      {
         return;
      }

      _inner.Revoke(tokenId, expiresAtUtc);

      var expUnix = ComputeExpiryUnixSeconds(expiresAtUtc);

      if (expUnix <= _timeProvider.GetUtcNow().ToUnixTimeSeconds())
      {
         return;
      }

      await PublishRevocationAsync(tokenId, expUnix, ct).ConfigureAwait(false);
   }

   /// <summary>Deterministically waits until all background revocations queued by <see cref="Revoke"/> have finished publishing.</summary>
   public ValueTask FlushAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _pendingBackgroundPublishes) == 0)
      {
         return ValueTask.CompletedTask;
      }

      Task waitTask;

      lock (_flushLock)
      {
         if (Volatile.Read(ref _pendingBackgroundPublishes) == 0)
         {
            return ValueTask.CompletedTask;
         }

         _idleSignal ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
         waitTask = _idleSignal.Task;
      }

      return new ValueTask(waitTask.WaitAsync(ct));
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

      _outboundChannel.Writer.TryComplete();
      _disposeCts.Cancel();

      IAsyncDisposable? sub;
      IDisposable? connectedReg;
      Task? pump;

      await _startGate.WaitAsync().ConfigureAwait(false);

      try
      {
         lock (_stateLock)
         {
            sub = _subscription;
            _subscription = null;
            connectedReg = _connectedRegistration;
            _connectedRegistration = null;
            pump = _pumpTask;
         }
      }
      finally
      {
         _startGate.Release();
      }

      try
      {
         if (pump is not null)
         {
            try
            {
               await pump.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
               // ignored
            }
         }

         ForceSignalIdle();

         connectedReg?.Dispose();

         if (sub is not null)
         {
            await sub.DisposeAsync().ConfigureAwait(false);
         }
      }
      finally
      {
         _startGate.Dispose();
         _disposeCts.Dispose();
         _keyRing?.Dispose();
      }
   }

   private void EnsurePumpStarted()
   {
      lock (_stateLock)
      {
         if (_pumpTask is not null || Volatile.Read(ref _disposed) != 0)
         {
            return;
         }

         _pumpTask = Task.Run(RunPublishPumpAsync);
      }
   }

   private async Task RunPublishPumpAsync()
   {
      var reader = _outboundChannel.Reader;
      var ct = _disposeCts.Token;

      try
      {
         while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
         {
            while (reader.TryRead(out var item))
            {
               try
               {
                  await PublishWithRetryAsync(item.TokenId, item.ExpiresAtUnix, ct).ConfigureAwait(false);
               }
               catch (OperationCanceledException) when (ct.IsCancellationRequested)
               {
                  return;
               }
               catch (Exception ex)
               {
                  Interlocked.Increment(ref _totalPublishFailures);
                  InvokeBackgroundPublishError(item.TokenId, ex);
               }
               finally
               {
                  DecrementPendingAndSignalIfIdle();
               }
            }
         }
      }
      catch (OperationCanceledException) when (ct.IsCancellationRequested)
      {
         // ignored
      }
      finally
      {
         if (Volatile.Read(ref _disposed) != 0)
         {
            ForceSignalIdle();
         }
      }
   }

   private async ValueTask PublishWithRetryAsync(string tokenId, long expiresAtUnix, CancellationToken ct)
   {
      for (var attempt = 0; ; attempt++)
      {
         try
         {
            await PublishRevocationAsync(tokenId, expiresAtUnix, ct).ConfigureAwait(false);
            return;
         }
         catch (OperationCanceledException) when (ct.IsCancellationRequested)
         {
            throw;
         }
         catch (ArgumentException)
         {
            throw;
         }
         catch (ObjectDisposedException)
         {
            throw;
         }
         catch (Exception ex) when (attempt < _maxPublishRetries && IsTransientPublishFailure(ex))
         {
            if (_retryBaseDelay > TimeSpan.Zero)
            {
               var multiplier = 1L << Math.Min(attempt, 10);
               var baseTicks = Math.Min(_retryBaseDelay.Ticks, MaxRetryDelayTicks);
               var delayTicks = Math.Min(baseTicks * multiplier, MaxRetryDelayTicks);
               await Task.Delay(TimeSpan.FromTicks(delayTicks), _timeProvider, ct).ConfigureAwait(false);
            }
         }
      }
   }

   private static bool IsTransientPublishFailure(Exception ex)
   {
      if (ex is InvalidOperationException ioe)
      {
         var msg = ioe.Message;

         if (msg.Contains("MaxPayloadBytes", StringComparison.Ordinal)
            || msg.Contains("maximum capacity", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("NotAuthorized", StringComparison.Ordinal)
            || msg.Contains("TopicNameInvalid", StringComparison.Ordinal)
            || msg.Contains("PayloadFormatInvalid", StringComparison.Ordinal)
            || msg.Contains("PacketTooLarge", StringComparison.Ordinal))
         {
            return false;
         }
      }

      return true;
   }

   private void EnsureConnectedHandlerRegistered()
   {
      lock (_stateLock)
      {
         if (_connectedRegistration is null && Volatile.Read(ref _disposed) == 0)
         {
            _connectedRegistration = _client.AddConnectedHandler(HandleClientConnectedAsync);
         }
      }
   }

   private ValueTask HandleClientConnectedAsync(ClientConnectedContext context, CancellationToken ct)
   {
      if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _started) == 0)
      {
         return ValueTask.CompletedTask;
      }

      return ResubscribeOnReconnectAsync(ct);
   }

   private async ValueTask ResubscribeOnReconnectAsync(CancellationToken ct)
   {
      try
      {
         await ResubscribeAsync(ct).ConfigureAwait(false);
      }
      catch (ObjectDisposedException)
      {
         // ignored
      }
      catch (OperationCanceledException)
      {
         // ignored
      }
      catch (Exception ex)
      {
         InvokeBackgroundPublishError(string.Empty, ex);
      }
   }

   private static long ComputeExpiryUnixSeconds(DateTimeOffset expiresAtUtc)
   {
      var expUnix = expiresAtUtc.ToUnixTimeSeconds();

      if (expiresAtUtc.UtcTicks % TimeSpan.TicksPerSecond != 0 && expUnix < MaxDateTimeOffsetUnixSeconds)
      {
         expUnix++;
      }

      return expUnix;
   }

   private async ValueTask PublishRevocationAsync(string tokenId, long expiresAtUnix, CancellationToken ct)
   {
      var nowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
      var remainingSeconds = expiresAtUnix - nowUnix;

      if (remainingSeconds <= 0)
      {
         return;
      }

      var effectiveExpiryInterval = (uint)Math.Min(remainingSeconds, _maxRevocationLifetimeSeconds);
      var clampedExpiresAtUnix = nowUnix + effectiveExpiryInterval;

      var segment = EncodeTopicSegment(tokenId);
      var topic = _revocationTopicPrefix + segment;
      var topicUtf8 = Encoding.UTF8.GetBytes(topic);

      using var payloadBuffer = new PooledByteBufferWriter(128, _maxPayloadBytes);

      using (var writer = new Utf8JsonWriter(payloadBuffer))
      {
         writer.WriteStartObject();
         writer.WriteString("tid"u8, tokenId);
         writer.WriteNumber("exp"u8, clampedExpiresAtUnix);
         writer.WriteEndObject();
      }

      var publishOptions = new PublishOptions(256)
      {
         TopicUtf8Bytes = topicUtf8,
         Payload = new ReadOnlySequence<byte>(payloadBuffer.WrittenMemory),
         QualityOfService = _options.QualityOfService,
         Retain = _options.RetainRevocations,
         MessageExpiryInterval = effectiveExpiryInterval,
         PayloadFormat = PayloadFormat.CharacterData,
         ContentTypeUtf8Bytes = MqttPipelineHeaders.JsonContentTypeUtf8
      };

      publishOptions.UserProperties.Add(MqttPipelineHeaders.NodeUtf8, _nodeIdUtf8);
      publishOptions.UserProperties.Add(
         MqttPipelineHeaders.RetainUtf8,
         _options.RetainRevocations ? MqttPipelineHeaders.RetainTrueUtf8 : MqttPipelineHeaders.RetainFalseUtf8);

      Span<byte> ttlBuf = stackalloc byte[16];

      if (Utf8Formatter.TryFormat(effectiveExpiryInterval, ttlBuf, out var ttlWritten))
      {
         publishOptions.UserProperties.Add(MqttPipelineHeaders.ExpiryIntervalUtf8, ttlBuf[..ttlWritten]);
      }

      AppendSignatureIfConfigured(publishOptions, topicUtf8, payloadBuffer.WrittenSpan);

      var result = await _client.PublishAsync(publishOptions, ct).ConfigureAwait(false);

      if (result.Failed || result.Success.ReasonCode >= PubAckReasonCode.UnspecifiedError)
      {
         var failureDetail = result.Failed
            ? "transport failure"
            : result.Success.ReasonCode.ToString();

         throw new InvalidOperationException(
            string.Create(
               CultureInfo.InvariantCulture,
               $"Failed to publish token revocation to '{topic}' ({failureDetail})."));
      }

      Interlocked.Increment(ref _totalPublished);
   }

   private ValueTask HandleIncomingRevocationAsync(MessageReceiveContext context, CancellationToken ct)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         context.ReasonCode = PubAckReasonCode.UnspecifiedError;
         return ValueTask.CompletedTask;
      }

      var message = context.Message;

      if (message.Payload.Length > _maxPayloadBytes)
      {
         Reject(context, message.Topic, PubAckReasonCode.QuotaExceeded, "Incoming revocation payload exceeds MaxPayloadBytes.");
         return ValueTask.CompletedTask;
      }

      if (_keyRing is not null && !VerifyIncomingSignature(context))
      {
         return ValueTask.CompletedTask;
      }

      if (MqttPipelineSignature.TryGetUserPropertyValue(message.UserProperties, MqttPipelineHeaders.RetainUtf8, out var retainRaw, out var duplicateRetain))
      {
         var isTrue = retainRaw.Span.SequenceEqual(MqttPipelineHeaders.RetainTrueUtf8);
         var isFalse = !isTrue && retainRaw.Span.SequenceEqual(MqttPipelineHeaders.RetainFalseUtf8);

         if ((!isTrue && !isFalse) || (isFalse && message.Retain))
         {
            Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Invalid revocation retain metadata header (pipeline.retain).");
            return ValueTask.CompletedTask;
         }
      }
      else if (duplicateRetain)
      {
         Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Duplicate revocation retain metadata header (pipeline.retain).");
         return ValueTask.CompletedTask;
      }

      if (MqttPipelineSignature.TryGetUserPropertyValue(message.UserProperties, MqttPipelineHeaders.ExpiryIntervalUtf8, out var ttlRaw, out var duplicateTtl))
      {
         if (!Utf8Parser.TryParse(ttlRaw.Span, out uint parsedTtl, out var consumed)
            || consumed != ttlRaw.Length
            || parsedTtl == 0
            || parsedTtl > _maxRevocationLifetimeSeconds)
         {
            Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Invalid revocation TTL metadata header (pipeline.ttl).");
            return ValueTask.CompletedTask;
         }
      }
      else if (duplicateTtl)
      {
         Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Duplicate revocation TTL metadata header (pipeline.ttl).");
         return ValueTask.CompletedTask;
      }

      if (!message.Retain
         && MqttPipelineSignature.TryGetUserPropertyString(message.UserProperties, MqttPipelineHeaders.NodeUtf8, out var originNode)
         && string.Equals(originNode, _options.NodeId, StringComparison.Ordinal))
      {
         return ValueTask.CompletedTask;
      }

      if (!message.Topic.StartsWith(_revocationTopicPrefix, StringComparison.Ordinal))
      {
         return ValueTask.CompletedTask;
      }

      var topicSegment = message.Topic[_revocationTopicPrefix.Length..];

      if (string.IsNullOrWhiteSpace(topicSegment) || message.Payload.IsEmpty)
      {
         return ValueTask.CompletedTask;
      }

      if (!TryParseRevocationPayload(message.Payload.Span, out var tokenId, out var expiresAtUnix)
         || string.IsNullOrWhiteSpace(tokenId))
      {
         Reject(context, message.Topic, PubAckReasonCode.PayloadFormatInvalid, "Malformed token revocation payload.");
         return ValueTask.CompletedTask;
      }

      if (!string.Equals(topicSegment, EncodeTopicSegment(tokenId), StringComparison.Ordinal))
      {
         Reject(context, message.Topic, PubAckReasonCode.NotAuthorized, "Revocation payload tokenId does not match MQTT topic segment.");
         return ValueTask.CompletedTask;
      }

      var nowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();

      if (expiresAtUnix <= nowUnix)
      {
         return ValueTask.CompletedTask;
      }

      var maxAllowedExp = nowUnix <= DateTimeOffset.MaxValue.ToUnixTimeSeconds() - _maxRevocationLifetimeSeconds
         ? nowUnix + _maxRevocationLifetimeSeconds
         : DateTimeOffset.MaxValue.ToUnixTimeSeconds();

      var effectiveExp = Math.Min(expiresAtUnix, maxAllowedExp);

      _inner.Revoke(tokenId, DateTimeOffset.FromUnixTimeSeconds(effectiveExp));
      Interlocked.Increment(ref _totalApplied);
      return ValueTask.CompletedTask;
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
            "Invalid HMAC-SHA256 signature on incoming token revocation.");

         return false;
      }

      return true;
   }

   private void AppendSignatureIfConfigured(
      PublishOptions options,
      ReadOnlySpan<byte> topicUtf8,
      ReadOnlySpan<byte> payloadUtf8)
   {
      if (_keyRing is null)
      {
         return;
      }

      Span<byte> sig = stackalloc byte[MqttPipelineSignature.SignatureUtf8Length];

      try
      {
         if (!_keyRing.TryWriteSignature(topicUtf8, payloadUtf8, options.UserProperties, _signatureHeaderUtf8, sig))
         {
            throw new ObjectDisposedException(nameof(MqttTokenRevocationSync));
         }

         options.UserProperties.Add(_signatureHeaderUtf8, sig);
      }
      finally
      {
         CryptographicOperations.ZeroMemory(sig);
      }
   }

   private void DecrementPendingAndSignalIfIdle()
   {
      if (Interlocked.Decrement(ref _pendingBackgroundPublishes) == 0)
      {
         TrySignalIdleIfZero();
      }
   }

   private void TrySignalIdleIfZero()
   {
      TaskCompletionSource? signal = null;

      lock (_flushLock)
      {
         if (Volatile.Read(ref _pendingBackgroundPublishes) == 0)
         {
            signal = _idleSignal;
            _idleSignal = null;
         }
      }

      signal?.TrySetResult();
   }

   private void ForceSignalIdle()
   {
      TaskCompletionSource? signal;

      lock (_flushLock)
      {
         Volatile.Write(ref _pendingBackgroundPublishes, 0);
         signal = _idleSignal;
         _idleSignal = null;
      }

      signal?.TrySetResult();
   }

   private void InvokeBackgroundPublishError(string tokenId, Exception exception)
   {
      try
      {
         _options.OnBackgroundPublishError?.Invoke(tokenId, exception);
      }
      catch
      {
         // ignored
      }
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

   internal static string EncodeTopicSegment(string tokenId)
   {
      if (IsPlainSafeSegment(tokenId.AsSpan()))
      {
         return tokenId;
      }

      var maxBytes = Encoding.UTF8.GetMaxByteCount(tokenId.Length);

      if (maxBytes <= 256)
      {
         Span<byte> utf8 = stackalloc byte[maxBytes];
         var written = Encoding.UTF8.GetBytes(tokenId.AsSpan(), utf8);
         return "~" + Base64Url.EncodeToString(utf8[..written]);
      }

      using var rented = new SpanOwner<byte>(maxBytes, clearArray: false);
      var count = Encoding.UTF8.GetBytes(tokenId.AsSpan(), rented.Span);
      return "~" + Base64Url.EncodeToString(rented.Span[..count]);
   }

   private static bool IsPlainSafeSegment(ReadOnlySpan<char> value)
   {
      if (value.IsEmpty)
      {
         return false;
      }

      for (var i = 0; i < value.Length; i++)
      {
         var c = value[i];
         var ok = c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-';

         if (!ok)
         {
            return false;
         }
      }

      return true;
   }

   internal static bool TryParseRevocationPayload(
      ReadOnlySpan<byte> payload,
      out string? tokenId,
      out long expiresAtUnix)
   {
      tokenId = null;
      expiresAtUnix = 0;

      if (payload.IsEmpty)
      {
         return false;
      }

      try
      {
         var reader = new Utf8JsonReader(payload);

         if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
         {
            return false;
         }

         var foundExp = false;

         while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
         {
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
               continue;
            }

            if (reader.ValueTextEquals("tid"u8))
            {
               if (!reader.Read())
               {
                  return false;
               }

               if (reader.TokenType == JsonTokenType.String)
               {
                  tokenId = reader.GetString();
               }
               else
               {
                  reader.Skip();
               }
            }
            else if (reader.ValueTextEquals("exp"u8))
            {
               if (!reader.Read())
               {
                  return false;
               }

               if (reader.TokenType == JsonTokenType.Number
                  && reader.TryGetInt64(out var parsedExp)
                  && parsedExp >= DateTimeOffset.MinValue.ToUnixTimeSeconds()
                  && parsedExp <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
               {
                  expiresAtUnix = parsedExp;
                  foundExp = true;
               }
               else
               {
                  reader.Skip();
               }
            }
            else
            {
               if (!reader.Read())
               {
                  return false;
               }

               reader.Skip();
            }
         }

         if (reader.TokenType != JsonTokenType.EndObject || reader.Read())
         {
            return false;
         }

         return foundExp && !string.IsNullOrWhiteSpace(tokenId);
      }
      catch (JsonException)
      {
         return false;
      }
   }
}
