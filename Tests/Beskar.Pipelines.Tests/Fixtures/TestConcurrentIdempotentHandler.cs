using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestConcurrentIdempotentHandler : ICommandHandler<TestConcurrentIdempotentCommand, PipelineResult<int>>
{
   private int _calls;

   public int Calls => Volatile.Read(ref _calls);

   public async ValueTask<PipelineResult<int>> HandleAsync(
      TestConcurrentIdempotentCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var current = Interlocked.Increment(ref _calls);

      if (command.Started is not null)
      {
         command.Started.TrySetResult();
      }

      if (command.Release is not null)
      {
         await command.Release.Task.WaitAsync(ct);
      }

      if (command.FailTransient)
      {
         return PipelineResult<int>.Fail(PipelineError.Unavailable("test.transient", "Temporary failure."));
      }

      if (command.FailConflict)
      {
         return PipelineResult<int>.Fail(PipelineError.Conflict("test.conflict", "Deterministic conflict."));
      }

      return PipelineResult<int>.Ok(current);
   }
}
