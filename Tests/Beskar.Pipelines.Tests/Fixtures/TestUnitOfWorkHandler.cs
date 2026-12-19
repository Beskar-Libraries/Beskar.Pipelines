using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestUnitOfWorkHandler(ScopedDbSession? session = null)
   : ICommandHandler<TestUnitOfWorkCommand, PipelineResult<Guid>>
{
   public ValueTask<PipelineResult<Guid>> HandleAsync(
      TestUnitOfWorkCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      if (session is null)
      {
         return ValueTask.FromResult(PipelineResult<Guid>.Ok(Guid.Empty));
      }

      if (!session.TransactionStarted)
      {
         return ValueTask.FromResult(PipelineResult<Guid>.Fail(PipelineError.Unexpected("uow.not_started", "No transaction.")));
      }

      if (command.ShouldFail)
      {
         return ValueTask.FromResult(PipelineResult<Guid>.Fail(PipelineError.Conflict("uow.fail", "Rollback requested.")));
      }

      return ValueTask.FromResult(PipelineResult<Guid>.Ok(session.InstanceId));
   }
}
