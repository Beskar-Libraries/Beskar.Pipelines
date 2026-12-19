using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public sealed class AuditedAutoNamedHTTPHandler : ICommandHandler<AuditedAutoNamedHTTPCommand, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      AuditedAutoNamedHTTPCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      if (command.Throw)
      {
         throw new InvalidOperationException("suppressed");
      }

      if (command.Fail)
      {
         return ValueTask.FromResult(PipelineResult<int>.Fail(PipelineError.Validation("v", "bad")));
      }

      return ValueTask.FromResult(PipelineResult<int>.Ok(1));
   }
}
