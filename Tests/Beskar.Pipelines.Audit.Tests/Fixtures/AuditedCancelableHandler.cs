using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public sealed class AuditedCancelableHandler : ICommandHandler<AuditedCancelableCommand, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      AuditedCancelableCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      if (command.ThrowCanceled)
      {
         ct.ThrowIfCancellationRequested();
      }

      return ValueTask.FromResult(PipelineResult<int>.Ok(1));
   }
}
