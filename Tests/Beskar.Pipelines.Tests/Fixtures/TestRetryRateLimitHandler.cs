using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestRetryRateLimitHandler : ICommandHandler<TestRetryRateLimitCommand, PipelineResult<int>>
{
   public int Calls { get; private set; }

   public ValueTask<PipelineResult<int>> HandleAsync(
      TestRetryRateLimitCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      Calls++;

      if (Calls <= command.FailCount)
      {
         return ValueTask.FromResult(PipelineResult<int>.Fail(PipelineError.Unavailable("transient", "Try again.")));
      }

      return ValueTask.FromResult(PipelineResult<int>.Ok(Calls));
   }
}
