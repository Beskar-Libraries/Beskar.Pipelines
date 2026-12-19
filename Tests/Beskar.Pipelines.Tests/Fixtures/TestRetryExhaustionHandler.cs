using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestRetryExhaustionHandler : ICommandHandler<TestRetryExhaustionCommand, PipelineResult<int>>
{
   private int _attempts;

   public int Attempts => Volatile.Read(ref _attempts);

   public ValueTask<PipelineResult<int>> HandleAsync(
      TestRetryExhaustionCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var count = Interlocked.Increment(ref _attempts);

      return command.Mode switch
      {
         "always-unavailable" => ValueTask.FromResult(PipelineResult<int>.Fail(PipelineError.Unavailable("retry.down", $"attempt-{count}"))),
         "validation" => ValueTask.FromResult(PipelineResult<int>.Fail(PipelineError.Validation("retry.bad", "Invalid"))),
         "throw" => throw new InvalidOperationException("Unhandled boom"),
         _ => ValueTask.FromResult(PipelineResult<int>.Ok(count))
      };
   }
}
