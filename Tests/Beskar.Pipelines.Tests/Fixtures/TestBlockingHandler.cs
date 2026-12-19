using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestBlockingHandler : ICommandHandler<TestBlockingCommand, PipelineResult<int>>
{
   private int _executions;

   public int Executions => Volatile.Read(ref _executions);

   public async ValueTask<PipelineResult<int>> HandleAsync(
      TestBlockingCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var n = Interlocked.Increment(ref _executions);
      command.Started.TrySetResult();
      await command.Release.Task.WaitAsync(ct).ConfigureAwait(false);

      if (command.ThrowOnRelease)
      {
         throw new InvalidOperationException("released-boom");
      }

      return PipelineResult<int>.Ok(n);
   }
}
