using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestPublicPipelineHandler : IQueryHandler<TestPublicPipelineQuery, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      TestPublicPipelineQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok($"{query.Echo}:{context.CorrelationId}"));
}
