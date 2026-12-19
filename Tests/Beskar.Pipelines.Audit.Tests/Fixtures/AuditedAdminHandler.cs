using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public sealed class AuditedAdminHandler : ICommandHandler<AuditedAdminCommand, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      AuditedAdminCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      if (command.ReturnForbidden)
      {
         return ValueTask.FromResult(PipelineResult<string>.Fail(PipelineError.Forbidden("admin.handler_denied", "Denied in handler.")));
      }

      return ValueTask.FromResult(PipelineResult<string>.Ok("admin-ok"));
   }
}
