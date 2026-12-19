using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class DelegateEventInvoker<TEvent>(
   Func<TEvent, PipelineContext, IServiceProvider, CancellationToken, ValueTask> invokeParallel)
   : IPipelineEventInvoker<TEvent>
   where TEvent : IEvent
{
   public bool HasLocalHandlers => true;

   public string? DistributedTopic => null;

   public ValueTask InvokeAsync(
      TEvent domainEvent,
      PipelineContext context,
      IServiceProvider services,
      CancellationToken ct)
      => invokeParallel(domainEvent, context, services, ct);

   public ValueTask InvokeParallelAsync(
      TEvent domainEvent,
      PipelineContext context,
      IServiceProvider services,
      CancellationToken ct)
      => invokeParallel(domainEvent, context, services, ct);
}
