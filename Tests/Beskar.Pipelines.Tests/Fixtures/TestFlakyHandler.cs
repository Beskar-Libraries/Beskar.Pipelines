using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestFlakyHandler : ICommandHandler<TestFlakyCommand, PipelineResult<int>>
{
   private int _attempts;

   public int Attempts => Volatile.Read(ref _attempts);

   public ValueTask<PipelineResult<int>> HandleAsync(
      TestFlakyCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var attempt = Interlocked.Increment(ref _attempts);

      if (attempt <= command.FailuresBeforeSuccess)
      {
         var error = command.UseValidationError
            ? PipelineError.Validation("bad.input", "Invalid.")
            : PipelineError.Unavailable("temp.outage", "Temporary outage.");

         return ValueTask.FromResult(PipelineResult<int>.Fail(error));
      }

      return ValueTask.FromResult(PipelineResult<int>.Ok(attempt));
   }
}
