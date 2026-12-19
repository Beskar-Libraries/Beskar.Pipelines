using System.Buffers;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Mqtt.Serialization;

/// <summary>
/// Pluggable, reflection-free event serializer used by <see cref="Bridge.MqttExternalEventBridge"/> and <see cref="Bridge.MqttEventSubscriber"/>.
/// </summary>
public interface IMqttEventSerializer
{
   /// <summary>UTF-8 MQTT v5.0 Content Type header value (for example, <c>application/json</c>).</summary>
   public ReadOnlyMemory<byte> ContentTypeUtf8 { get; }

   /// <summary>Whether serialized payloads are valid UTF-8 character data.</summary>
   public bool IsUtf8Text { get; }

   /// <summary>Serializes <paramref name="domainEvent"/> directly into <paramref name="destination"/>.</summary>
   public void Serialize<TEvent>(TEvent domainEvent, IBufferWriter<byte> destination)
      where TEvent : IEvent;

   /// <summary>Deserializes a payload buffer into <typeparamref name="TEvent"/>.</summary>
   public TEvent? Deserialize<TEvent>(ReadOnlySpan<byte> payload)
      where TEvent : IEvent;
}
