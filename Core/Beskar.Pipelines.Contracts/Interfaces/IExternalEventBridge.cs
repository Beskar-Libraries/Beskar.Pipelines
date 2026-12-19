using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Optional outbound bridge forwarding <c>[DistributedEvent]</c> messages to external brokers, MQTT, or an outbox.
/// </summary>
public interface IExternalEventBridge
{
   /// <summary>Forwards <paramref name="domainEvent"/> to <paramref name="topic"/>.</summary>
   public ValueTask PublishAsync<TEvent>(
      string topic,
      TEvent domainEvent,
      PipelineContext context,
      CancellationToken ct = default)
      where TEvent : IEvent;
}
