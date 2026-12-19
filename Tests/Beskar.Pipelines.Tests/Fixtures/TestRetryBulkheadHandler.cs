using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestRetryBulkheadHandler : ICommandHandler<TestRetryBulkheadCommand, PipelineResult<int>>
{
   private int _calls;

   public int Calls => Volatile.Read(ref _calls);

   public async ValueTask<PipelineResult<int>> HandleAsync(
      TestRetryBulkheadCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var count = Interlocked.Increment(ref _calls);
      command.Started?.TrySetResult();

      if (command.Release is not null)
      {
         await command.Release.Task.WaitAsync(ct);
      }

      return PipelineResult<int>.Ok(count);
   }
}
