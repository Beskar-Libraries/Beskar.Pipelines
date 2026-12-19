using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public sealed class AuditedCachedHandler : IQueryHandler<AuditedCachedQuery, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      AuditedCachedQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Ok(query.Key * 10));
}
