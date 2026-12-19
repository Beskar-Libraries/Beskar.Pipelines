using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

public sealed class DarkLaunchHandler : IQueryHandler<DarkLaunchQuery, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      DarkLaunchQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok("visible"));
}
