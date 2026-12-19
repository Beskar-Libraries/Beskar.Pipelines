using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Root dispatch entry point augmented at compile time with zero-boxing <c>SendAsync</c> and <c>StreamAsync</c> extensions
/// and built-in cross-assembly <c>PublishAsync</c> / <c>PublishParallelAsync</c> event fan-out.
/// </summary>
public interface IPipelineDispatcher
{
   /// <summary>Service provider backing handler and stage resolution.</summary>
   public IServiceProvider Services { get; }

   /// <summary>Optional external event bridge for <c>[DistributedEvent]</c> propagation.</summary>
   public IExternalEventBridge? EventBridge { get; }

   /// <summary>Rents and initializes a pooled <see cref="PipelineContext"/> for <paramref name="transport"/>.</summary>
   public PipelineContext RentContext(ITransportContext transport);

   /// <summary>Resets and returns <paramref name="context"/> back to the pool.</summary>
   public void ReturnContext(PipelineContext context);

   /// <summary>Publishes <paramref name="domainEvent"/> sequentially to all registered handlers across all loaded pipeline assemblies and optional <see cref="EventBridge"/>.</summary>
   public ValueTask PublishAsync<TEvent>(
      TEvent domainEvent,
      PipelineContext context,
      CancellationToken ct = default)
      where TEvent : IEvent;

   /// <summary>Publishes <paramref name="domainEvent"/> concurrently to all registered handlers across all loaded pipeline assemblies and optional <see cref="EventBridge"/>.</summary>
   public ValueTask PublishParallelAsync<TEvent>(
      TEvent domainEvent,
      PipelineContext context,
      CancellationToken ct = default)
      where TEvent : IEvent;
}
