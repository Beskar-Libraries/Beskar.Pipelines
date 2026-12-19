using Beskar.Pipelines.Benchmarks.Requests;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Benchmarks.Handlers;

public sealed class BenchEventHandlerA : IEventHandler<BenchEvent>
{
   public int Count { get; private set; }

   public ValueTask HandleAsync(BenchEvent domainEvent, PipelineContext context, CancellationToken ct)
   {
      Count += domainEvent.Id;
      return ValueTask.CompletedTask;
   }
}
