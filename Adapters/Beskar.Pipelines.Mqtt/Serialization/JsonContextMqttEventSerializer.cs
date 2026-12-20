using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Mqtt.Security;

namespace Beskar.Pipelines.Mqtt.Serialization;

/// <summary>
/// Zero-reflection, NativeAOT-compatible <see cref="IMqttEventSerializer"/> backed by one or more source-generated <see cref="JsonSerializerContext"/> instances.
/// </summary>
public sealed class JsonContextMqttEventSerializer : IMqttEventSerializer
{
   private readonly JsonSerializerContext[] _contexts;

   /// <summary>Initializes a serializer using a single source-generated <see cref="JsonSerializerContext"/>.</summary>
   public JsonContextMqttEventSerializer(JsonSerializerContext context)
   {
      ArgumentNullException.ThrowIfNull(context);
      _contexts = [context];
   }

   /// <summary>Initializes a serializer checking multiple source-generated <see cref="JsonSerializerContext"/> instances in order.</summary>
   public JsonContextMqttEventSerializer(params JsonSerializerContext[] contexts)
   {
      ArgumentNullException.ThrowIfNull(contexts);

      if (contexts.Length == 0)
      {
         throw new ArgumentException("At least one JsonSerializerContext must be provided.", nameof(contexts));
      }

      for (var i = 0; i < contexts.Length; i++)
      {
         ArgumentNullException.ThrowIfNull(contexts[i], nameof(contexts));
      }

      _contexts = [.. contexts];
   }

   /// <inheritdoc />
   public ReadOnlyMemory<byte> ContentTypeUtf8 => MqttPipelineHeaders.JsonContentTypeUtf8;

   /// <inheritdoc />
   public bool IsUtf8Text => true;

   /// <inheritdoc />
   public void Serialize<TEvent>(TEvent domainEvent, IBufferWriter<byte> destination)
      where TEvent : IEvent
   {
      ArgumentNullException.ThrowIfNull(domainEvent);
      ArgumentNullException.ThrowIfNull(destination);

      var typeInfo = ResolveTypeInfo<TEvent>();

      using var writer = new Utf8JsonWriter(
         destination,
         new JsonWriterOptions { Encoder = typeInfo.Options.Encoder });

      JsonSerializer.Serialize(writer, domainEvent, typeInfo);
   }

   /// <inheritdoc />
   public TEvent? Deserialize<TEvent>(ReadOnlySpan<byte> payload)
      where TEvent : IEvent
   {
      if (payload.IsEmpty)
      {
         return default;
      }

      var typeInfo = ResolveTypeInfo<TEvent>();
      return JsonSerializer.Deserialize(payload, typeInfo);
   }

   private JsonTypeInfo<TEvent> ResolveTypeInfo<TEvent>()
      where TEvent : IEvent
   {
      for (var i = 0; i < _contexts.Length; i++)
      {
         if (_contexts[i].GetTypeInfo(typeof(TEvent)) is JsonTypeInfo<TEvent> typed)
         {
            return typed;
         }
      }

      throw new InvalidOperationException(
         string.Create(
            CultureInfo.InvariantCulture,
            $"No source-generated JsonTypeInfo<{typeof(TEvent).Name}> was found in the configured JsonSerializerContext instances. Register [JsonSerializable(typeof({typeof(TEvent).Name}))] on your context."));
   }
}
