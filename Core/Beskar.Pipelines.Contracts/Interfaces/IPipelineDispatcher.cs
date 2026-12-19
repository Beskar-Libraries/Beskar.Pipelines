using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Root dispatch entry point augmented at compile time with zero-boxing <c>SendAsync</c>, <c>StreamAsync</c>, and <c>PublishAsync</c> extensions.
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
}
