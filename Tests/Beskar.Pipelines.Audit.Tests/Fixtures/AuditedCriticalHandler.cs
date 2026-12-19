using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public sealed class AuditedCriticalHandler : ICommandHandler<AuditedCriticalCommand, PipelineResult<PipelineUnit>>
{
   public ValueTask<PipelineResult<PipelineUnit>> HandleAsync(
      AuditedCriticalCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineUnit.Ok);
}
