using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Dispatch;

/// <summary>
/// Scoped pipeline dispatcher delegating <see cref="PipelineContext"/> pooling to a shared singleton <see cref="PipelineContextPool"/>.
/// </summary>
public sealed class PipelineDispatcher : IPipelineDispatcher
{
   private readonly PipelineContextPool _contextPool;

   /// <summary>Initializes a new <see cref="PipelineDispatcher"/>.</summary>
   public PipelineDispatcher(
      IServiceProvider services,
      PipelineContextPool contextPool,
      IExternalEventBridge? eventBridge = null)
   {
      ArgumentNullException.ThrowIfNull(services);
      ArgumentNullException.ThrowIfNull(contextPool);

      Services = services;
      _contextPool = contextPool;
      EventBridge = eventBridge;
   }

   /// <inheritdoc />
   public IServiceProvider Services { get; }

   /// <inheritdoc />
   public IExternalEventBridge? EventBridge { get; }

   /// <inheritdoc />
   public PipelineContext RentContext(ITransportContext transport)
      => _contextPool.Rent(transport);

   /// <inheritdoc />
   public void ReturnContext(PipelineContext context)
      => _contextPool.Return(context);
}
