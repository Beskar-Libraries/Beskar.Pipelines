using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public sealed class AuditedOrderHandler : ICommandHandler<AuditedOrderCommand, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      AuditedOrderCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      if (command.Throw)
      {
         throw new InvalidOperationException("boom");
      }

      if (command.Fail)
      {
         return ValueTask.FromResult(PipelineResult<string>.Fail(PipelineError.Conflict("order.dup", "Duplicate.")));
      }

      return ValueTask.FromResult(PipelineResult<string>.Ok(command.OrderId));
   }
}
