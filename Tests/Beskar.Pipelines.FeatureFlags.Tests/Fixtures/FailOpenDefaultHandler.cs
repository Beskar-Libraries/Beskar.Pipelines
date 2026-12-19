using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

public sealed class FailOpenDefaultHandler : IQueryHandler<FailOpenDefaultQuery, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      FailOpenDefaultQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok("fail-open-ok"));
}
