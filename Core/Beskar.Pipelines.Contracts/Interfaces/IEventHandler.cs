using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Handles a published <typeparamref name="TEvent"/> within the pipeline dispatch graph.
/// </summary>
public interface IEventHandler<in TEvent>
   where TEvent : IEvent
{
   /// <summary>Processes <paramref name="domainEvent"/> using <paramref name="context"/>.</summary>
   public ValueTask HandleAsync(
      TEvent domainEvent,
      PipelineContext context,
      CancellationToken ct = default);
}
