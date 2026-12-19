using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestTimeoutRetryHandler : ICommandHandler<TestTimeoutRetryCommand, PipelineResult<int>>
{
   private int _attempts;

   public int Attempts => Volatile.Read(ref _attempts);

   public ValueTask<PipelineResult<int>> HandleAsync(
      TestTimeoutRetryCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      Interlocked.Increment(ref _attempts);
      return ValueTask.FromResult(PipelineResult<int>.Fail(PipelineError.Unavailable("busy", "Still busy.")));
   }
}
