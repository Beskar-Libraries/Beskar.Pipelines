using System.Collections.Concurrent;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class RecordingExternalEventBridge : IExternalEventBridge
{
   public ConcurrentQueue<(string Topic, IEvent Event, string CorrelationId)> Published { get; } = new();

   public ValueTask PublishAsync<TEvent>(
      string topic,
      TEvent domainEvent,
      PipelineContext context,
      CancellationToken ct = default)
      where TEvent : IEvent
   {
      Published.Enqueue((topic, domainEvent, context.CorrelationId));
      return ValueTask.CompletedTask;
   }
}
