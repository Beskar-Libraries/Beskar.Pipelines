using System.Buffers;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Mqtt.Serialization;

namespace Beskar.Pipelines.Mqtt.Tests.Fixtures;

public sealed class ThrowingMqttEventSerializer(Func<Exception> exceptionFactory) : IMqttEventSerializer
{
   private readonly Func<Exception> _exceptionFactory = exceptionFactory;

   public ReadOnlyMemory<byte> ContentTypeUtf8 => "application/octet-stream"u8.ToArray();

   public bool IsUtf8Text => false;

   public void Serialize<TEvent>(TEvent domainEvent, IBufferWriter<byte> destination)
      where TEvent : IEvent
   {
      var span = destination.GetSpan(2);
      span[0] = 1;
      span[1] = 2;
      destination.Advance(2);
   }

   public TEvent? Deserialize<TEvent>(ReadOnlySpan<byte> payload)
      where TEvent : IEvent
      => throw _exceptionFactory();
}
