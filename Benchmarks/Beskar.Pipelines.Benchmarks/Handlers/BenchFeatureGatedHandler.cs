using Beskar.Pipelines.Benchmarks.Requests;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Benchmarks.Handlers;

[PipelineHandler(ServiceLifetime.Singleton)]
public sealed class BenchFeatureGatedHandler : IQueryHandler<BenchFeatureGatedQuery, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      BenchFeatureGatedQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Ok(query.Value + 1));
}
