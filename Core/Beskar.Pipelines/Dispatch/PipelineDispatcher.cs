using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Dispatch;

/// <summary>
/// Scoped pipeline dispatcher delegating <see cref="PipelineContext"/> pooling to a shared singleton <see cref="PipelineContextPool"/>
/// and routing cross-assembly events through <see cref="PipelineEventDispatch{TEvent}"/>.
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

   /// <inheritdoc />
   public ValueTask PublishAsync<TEvent>(
      TEvent domainEvent,
      PipelineContext context,
      CancellationToken ct = default)
      where TEvent : IEvent
   {
      var dispatch = Services.GetService<PipelineEventDispatch<TEvent>>();
      return dispatch is not null
         ? dispatch.PublishAsync(domainEvent, context, Services, EventBridge, ct)
         : ValueTask.CompletedTask;
   }

   /// <inheritdoc />
   public ValueTask PublishParallelAsync<TEvent>(
      TEvent domainEvent,
      PipelineContext context,
      CancellationToken ct = default)
      where TEvent : IEvent
   {
      var dispatch = Services.GetService<PipelineEventDispatch<TEvent>>();
      return dispatch is not null
         ? dispatch.PublishParallelAsync(domainEvent, context, Services, EventBridge, ct)
         : ValueTask.CompletedTask;
   }
}
