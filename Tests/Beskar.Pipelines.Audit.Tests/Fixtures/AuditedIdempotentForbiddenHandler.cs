using Beskar.Pipelines.Audit.Tests.Fixtures;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public sealed class AuditedIdempotentForbiddenHandler : ICommandHandler<AuditedIdempotentForbiddenCommand, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(AuditedIdempotentForbiddenCommand command, PipelineContext context, CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Fail(PipelineError.Forbidden("domain.denied", "Denied by domain rule.")));
}
