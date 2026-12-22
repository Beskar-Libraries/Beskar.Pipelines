using System.Buffers;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Beskar.Memory.Owners;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Mqtt.Internal;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Security;
using Beskar.Pipelines.Mqtt.Serialization;

namespace Beskar.Pipelines.Mqtt.Bridge;

/// <summary>
/// High-throughput <see cref="IExternalEventBridge"/> forwarding <c>[DistributedEvent]</c> messages over MQTT v5.0
/// with context metadata headers, replay metadata, pooled serialization buffers, and optional canonical HMAC-SHA256 signing.
/// </summary>
public sealed class MqttExternalEventBridge : IExternalEventBridge, IDisposable
{
   private const int MaxCachedTopics = 512;
   private const int MaxCachedEventTypes = 512;
   private const int NonceByteLength = 16;

   private readonly IMqttClient _client;
   private readonly IMqttEventSerializer _serializer;
   private readonly MqttPipelineOptions _options;
   private readonly TimeProvider _timeProvider;
   private readonly string _eventsTopicPrefix;
   private readonly byte[] _nodeIdUtf8;
   private readonly byte[] _signatureHeaderUtf8;
   private readonly MqttKeyRing? _keyRing;
   private readonly int _maxPayloadBytes;

   private readonly ConcurrentDictionary<string, byte[]> _topicCache = new(StringComparer.Ordinal);
   private readonly ConcurrentDictionary<Type, byte[]> _eventTypeCache = new();

   private long _totalPublished;
   private int _disposed;

   /// <summary>Initializes a new <see cref="MqttExternalEventBridge"/>.</summary>
   public MqttExternalEventBridge(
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

      var prefix = MqttPipelineSignature.NormalizePrefix(_options.TopicPrefix, nameof(options));
      _eventsTopicPrefix = $"{prefix}/events/";
      _nodeIdUtf8 = Encoding.UTF8.GetBytes(_options.NodeId);
      _maxPayloadBytes = _options.MaxPayloadBytes;

      var headerName = MqttPipelineSignature.NormalizeSignatureHeaderName(_options.SignatureHeaderName, nameof(options));

      _signatureHeaderUtf8 = Encoding.UTF8.GetBytes(headerName);
      _keyRing = MqttKeyRing.CreateOptional(_options, nameof(options));
   }

   /// <summary>Total distributed events published to the MQTT broker.</summary>
   public long TotalPublished => Volatile.Read(ref _totalPublished);

   /// <inheritdoc />
   public async ValueTask PublishAsync<TEvent>(
      string topic,
      TEvent domainEvent,
      PipelineContext context,
      CancellationToken ct = default)
      where TEvent : IEvent
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
      ArgumentException.ThrowIfNullOrWhiteSpace(topic);
      ArgumentNullException.ThrowIfNull(domainEvent);
      ArgumentNullException.ThrowIfNull(context);

      var trimmedTopic = topic.Trim('/');

      if (string.IsNullOrWhiteSpace(trimmedTopic)
         || MqttPipelineSignature.ContainsInvalidTopicChars(trimmedTopic.AsSpan(), allowSlash: true))
      {
         throw new ArgumentException("Event topic must be a valid non-wildcard MQTT topic segment.", nameof(topic));
      }

      var fullTopicUtf8 = ResolveFullTopicUtf8(trimmedTopic);

      using var payloadBuffer = new PooledByteBufferWriter(256, _maxPayloadBytes);
      _serializer.Serialize(domainEvent, payloadBuffer);

      var publishOptions = new PublishOptions(256)
      {
         TopicUtf8Bytes = fullTopicUtf8,
         Payload = payloadBuffer.WrittenMemory.IsEmpty
            ? ReadOnlySequence<byte>.Empty
            : new ReadOnlySequence<byte>(payloadBuffer.WrittenMemory),
         QualityOfService = _options.QualityOfService,
         Retain = false,
         PayloadFormat = _serializer.IsUtf8Text ? PayloadFormat.CharacterData : PayloadFormat.Unspecified,
         ContentTypeUtf8Bytes = _serializer.ContentTypeUtf8
      };

      publishOptions.UserProperties.Add(MqttPipelineHeaders.NodeUtf8, _nodeIdUtf8);
      publishOptions.UserProperties.Add(MqttPipelineHeaders.EventTypeUtf8, ResolveEventTypeUtf8(typeof(TEvent)));
      publishOptions.UserProperties.Add(MqttPipelineHeaders.RetainUtf8, MqttPipelineHeaders.RetainFalseUtf8);
      AppendReplayHeaders(publishOptions);

      AddUtf8PropertyIfNonEmpty(publishOptions, MqttPipelineHeaders.CorrelationIdUtf8, context.CorrelationId);
      AddUtf8PropertyIfNonEmpty(publishOptions, MqttPipelineHeaders.TenantIdUtf8, context.Principal.TenantId);
      AddUtf8PropertyIfNonEmpty(publishOptions, MqttPipelineHeaders.UserIdUtf8, context.UserId);
      AddUtf8PropertyIfNonEmpty(publishOptions, MqttPipelineHeaders.LanguageUtf8, context.Language);

      AppendSignatureIfConfigured(publishOptions, fullTopicUtf8, payloadBuffer.WrittenSpan);

      var result = await _client.PublishAsync(publishOptions, ct).ConfigureAwait(false);

      if (result.Failed || result.Success.ReasonCode >= PubAckReasonCode.UnspecifiedError)
      {
         var failureDetail = result.Failed
            ? "transport failure"
            : result.Success.ReasonCode.ToString();

         throw new InvalidOperationException(
            string.Create(
               CultureInfo.InvariantCulture,
               $"Failed to publish distributed event to '{_eventsTopicPrefix}{trimmedTopic}' ({failureDetail})."));
      }

      Interlocked.Increment(ref _totalPublished);
   }

   /// <inheritdoc />
   public void Dispose()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      _keyRing?.Dispose();
   }

   private byte[] ResolveFullTopicUtf8(string trimmedTopic)
   {
      if (_topicCache.TryGetValue(trimmedTopic, out var cached))
      {
         return cached;
      }

      var bytes = Encoding.UTF8.GetBytes(_eventsTopicPrefix + trimmedTopic);

      if (_topicCache.Count < MaxCachedTopics)
      {
         _topicCache.TryAdd(trimmedTopic, bytes);
      }

      return bytes;
   }

   private byte[] ResolveEventTypeUtf8(Type eventType)
   {
      if (_eventTypeCache.TryGetValue(eventType, out var cached))
      {
         return cached;
      }

      var bytes = Encoding.UTF8.GetBytes(eventType.Name);

      if (_eventTypeCache.Count < MaxCachedEventTypes)
      {
         _eventTypeCache.TryAdd(eventType, bytes);
      }

      return bytes;
   }

   private void AppendReplayHeaders(PublishOptions options)
   {
      var nowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
      Span<byte> tsBuf = stackalloc byte[24];

      if (Utf8Formatter.TryFormat(nowUnix, tsBuf, out var tsWritten))
      {
         options.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsBuf[..tsWritten]);
      }

      Span<byte> nonceRaw = stackalloc byte[NonceByteLength];
      Span<byte> nonceHex = stackalloc byte[NonceByteLength * 2];

      RandomNumberGenerator.Fill(nonceRaw);
      Convert.TryToHexStringLower(nonceRaw, nonceHex, out _);
      options.UserProperties.Add(MqttPipelineHeaders.NonceUtf8, nonceHex);
   }

   private static void AddUtf8PropertyIfNonEmpty(
      PublishOptions options,
      ReadOnlySpan<byte> keyUtf8,
      string? value)
   {
      if (string.IsNullOrEmpty(value))
      {
         return;
      }

      var maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);

      if (maxBytes <= 256)
      {
         Span<byte> scratch = stackalloc byte[maxBytes];
         var written = Encoding.UTF8.GetBytes(value.AsSpan(), scratch);
         options.UserProperties.Add(keyUtf8, scratch[..written]);
         return;
      }

      using var rented = new SpanOwner<byte>(maxBytes, clearArray: false);
      var count = Encoding.UTF8.GetBytes(value.AsSpan(), rented.Span);
      options.UserProperties.Add(keyUtf8, rented.Span[..count]);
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
            throw new ObjectDisposedException(nameof(MqttExternalEventBridge));
         }

         options.UserProperties.Add(_signatureHeaderUtf8, sig);
      }
      finally
      {
         CryptographicOperations.ZeroMemory(sig);
      }
   }
}
