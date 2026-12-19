using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

public sealed class UngatedHandler : IQueryHandler<UngatedQuery, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      UngatedQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Ok(9));
}
