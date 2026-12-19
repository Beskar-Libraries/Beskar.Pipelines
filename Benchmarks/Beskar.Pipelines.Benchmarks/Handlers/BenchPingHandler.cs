using Beskar.Pipelines.Benchmarks.Requests;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Benchmarks.Handlers;

[PipelineHandler(ServiceLifetime.Singleton)]
public sealed class BenchPingHandler : IQueryHandler<BenchPingQuery, int>
{
   public ValueTask<int> HandleAsync(BenchPingQuery query, PipelineContext context, CancellationToken ct)
      => ValueTask.FromResult(query.Id + 1);
}
