using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public sealed class AuditedScopedIdempotentHandler : ICommandHandler<AuditedScopedIdempotentCommand, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      AuditedScopedIdempotentCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok(command.Value));
}
