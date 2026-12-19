using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestSkippedStageHandler : IQueryHandler<TestSkippedStageQuery, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      TestSkippedStageQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok(context.CorrelationId));
}
