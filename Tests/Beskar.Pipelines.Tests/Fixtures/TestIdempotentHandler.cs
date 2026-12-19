using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestIdempotentHandler : ICommandHandler<TestIdempotentCommand, PipelineResult<int>>
{
   private int _invocations;

   public int Invocations => Volatile.Read(ref _invocations);

   public ValueTask<PipelineResult<int>> HandleAsync(
      TestIdempotentCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var count = Interlocked.Increment(ref _invocations);

      if (command.FailTransiently)
      {
         return ValueTask.FromResult(PipelineResult<int>.Fail(PipelineError.Unavailable("downstream.down", "Unavailable.")));
      }

      return ValueTask.FromResult(PipelineResult<int>.Ok(count));
   }
}
