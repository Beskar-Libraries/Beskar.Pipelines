using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

public sealed class CustomCodeRolloutHandler : IQueryHandler<CustomCodeRolloutQuery, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      CustomCodeRolloutQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok($"rolled:{context.UserId}"));
}
