using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public sealed class UnauditedHandler : IQueryHandler<UnauditedQuery, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      UnauditedQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Ok(7));
}
