using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Compile-time generated per-assembly invoker executing all <see cref="IEventHandler{TEvent}"/> registrations for <typeparamref name="TEvent"/> without reflection.
/// </summary>
public interface IPipelineEventInvoker<TEvent>
   where TEvent : IEvent
{
   /// <summary>Optional <c>[DistributedEvent]</c> topic associated with <typeparamref name="TEvent"/>.</summary>
   public string? DistributedTopic { get; }

   /// <summary>Whether this invoker dispatches to at least one local <see cref="IEventHandler{TEvent}"/>.</summary>
   public bool HasLocalHandlers { get; }

   /// <summary>Invokes all local handlers in this assembly sequentially.</summary>
   public ValueTask InvokeAsync(
      TEvent domainEvent,
      PipelineContext context,
      IServiceProvider services,
      CancellationToken ct);

   /// <summary>Invokes all local handlers in this assembly concurrently.</summary>
   public ValueTask InvokeParallelAsync(
      TEvent domainEvent,
      PipelineContext context,
      IServiceProvider services,
      CancellationToken ct);
}
