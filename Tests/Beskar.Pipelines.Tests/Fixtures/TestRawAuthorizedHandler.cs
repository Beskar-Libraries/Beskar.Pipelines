using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestRawAuthorizedHandler : IQueryHandler<TestRawAuthorizedQuery, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      TestRawAuthorizedQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok($"raw-auth:{context.UserId}:{context.CorrelationId}"));
}
