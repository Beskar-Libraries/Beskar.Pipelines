using System.Runtime.ExceptionServices;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Dispatch;

/// <summary>
/// Singleton per-event fan-out coordinator aggregating compile-time <see cref="IPipelineEventInvoker{TEvent}"/> modules across assemblies without reflection.
/// </summary>
public sealed class PipelineEventDispatch<TEvent>
   where TEvent : IEvent
{
   private readonly IPipelineEventInvoker<TEvent>[] _invokers;
   private readonly string? _distributedTopic;

   /// <summary>Initializes a new <see cref="PipelineEventDispatch{TEvent}"/> from all module invokers registered in DI.</summary>
   public PipelineEventDispatch(IEnumerable<IPipelineEventInvoker<TEvent>> invokers)
   {
      ArgumentNullException.ThrowIfNull(invokers);

      var active = new List<IPipelineEventInvoker<TEvent>>();
      string? topic = null;

      foreach (var invoker in invokers)
      {
         if (topic is null && !string.IsNullOrWhiteSpace(invoker.DistributedTopic))
         {
            topic = invoker.DistributedTopic;
         }

         if (invoker.HasLocalHandlers)
         {
            active.Add(invoker);
         }
      }

      _invokers = [.. active];
      _distributedTopic = topic;
   }

   /// <summary>Dispatches <paramref name="domainEvent"/> sequentially across all registered module invokers and optional <paramref name="bridge"/>.</summary>
   public ValueTask PublishAsync(
      TEvent domainEvent,
      PipelineContext context,
      IServiceProvider services,
      IExternalEventBridge? bridge,
      CancellationToken ct)
   {
      var hasBridge = _distributedTopic is not null && bridge is not null;

      if (_invokers.Length == 0 && !hasBridge)
      {
         return ValueTask.CompletedTask;
      }

      if (_invokers.Length == 1 && !hasBridge)
      {
         return _invokers[0].InvokeAsync(domainEvent, context, services, ct);
      }

      return PublishMultiAsync(domainEvent, context, services, bridge, ct);
   }

   /// <summary>Dispatches <paramref name="domainEvent"/> concurrently across all registered module invokers and optional <paramref name="bridge"/>.</summary>
   public ValueTask PublishParallelAsync(
      TEvent domainEvent,
      PipelineContext context,
      IServiceProvider services,
      IExternalEventBridge? bridge,
      CancellationToken ct)
   {
      var hasBridge = _distributedTopic is not null && bridge is not null;

      if (_invokers.Length == 0 && !hasBridge)
      {
         return ValueTask.CompletedTask;
      }

      if (_invokers.Length == 1 && !hasBridge)
      {
         return _invokers[0].InvokeParallelAsync(domainEvent, context, services, ct);
      }

      return PublishParallelMultiAsync(domainEvent, context, services, bridge, ct);
   }

   private async ValueTask PublishMultiAsync(
      TEvent domainEvent,
      PipelineContext context,
      IServiceProvider services,
      IExternalEventBridge? bridge,
      CancellationToken ct)
   {
      for (var i = 0; i < _invokers.Length; i++)
      {
         await _invokers[i].InvokeAsync(domainEvent, context, services, ct).ConfigureAwait(false);
      }

      if (_distributedTopic is not null && bridge is not null)
      {
         await bridge.PublishAsync(_distributedTopic, domainEvent, context, ct).ConfigureAwait(false);
      }
   }

   private async ValueTask PublishParallelMultiAsync(
      TEvent domainEvent,
      PipelineContext context,
      IServiceProvider services,
      IExternalEventBridge? bridge,
      CancellationToken ct)
   {
      if (_invokers.Length == 1)
      {
         await _invokers[0].InvokeParallelAsync(domainEvent, context, services, ct).ConfigureAwait(false);
      }
      else if (_invokers.Length > 1)
      {
         var tasks = new Task[_invokers.Length];
         List<Exception>? syncExceptions = null;
         var startedCount = 0;

         for (var i = 0; i < _invokers.Length; i++)
         {
            try
            {
               tasks[startedCount] = _invokers[i].InvokeParallelAsync(domainEvent, context, services, ct).AsTask();
               startedCount++;
            }
            catch (Exception ex)
            {
               syncExceptions ??= [];
               syncExceptions.Add(ex);
            }
         }

         if (syncExceptions is null)
         {
            await Task.WhenAll(tasks).ConfigureAwait(false);
         }
         else
         {
            await AwaitStartedAndRethrowAsync(tasks, startedCount, syncExceptions).ConfigureAwait(false);
         }
      }

      if (_distributedTopic is not null && bridge is not null)
      {
         await bridge.PublishAsync(_distributedTopic, domainEvent, context, ct).ConfigureAwait(false);
      }
   }

   private static async ValueTask AwaitStartedAndRethrowAsync(
      Task[] tasks,
      int startedCount,
      List<Exception> syncExceptions)
   {
      if (startedCount > 0)
      {
         var started = startedCount == tasks.Length ? tasks : tasks[..startedCount];
         var whenAll = Task.WhenAll(started);

         try
         {
            await whenAll.ConfigureAwait(false);
         }
         catch (Exception ex)
         {
            if (whenAll.Exception is { InnerExceptions.Count: > 0 } agg)
            {
               syncExceptions.AddRange(agg.InnerExceptions);
            }
            else
            {
               syncExceptions.Add(ex);
            }
         }
      }

      if (syncExceptions.Count == 1)
      {
         ExceptionDispatchInfo.Capture(syncExceptions[0]).Throw();
      }

      throw new AggregateException(syncExceptions);
   }
}
