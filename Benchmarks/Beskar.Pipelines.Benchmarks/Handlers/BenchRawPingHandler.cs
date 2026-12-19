using Beskar.Pipelines.Benchmarks.Requests;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Benchmarks.Handlers;

[PipelineHandler(ServiceLifetime.Singleton)]
public sealed class BenchRawPingHandler : IQueryHandler<BenchRawPingQuery, int>
{
   public ValueTask<int> HandleAsync(BenchRawPingQuery query, PipelineContext context, CancellationToken ct)
      => ValueTask.FromResult(query.Id + 1);
}
