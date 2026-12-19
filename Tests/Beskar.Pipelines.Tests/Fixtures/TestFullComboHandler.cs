using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestFullComboHandler(StageTraceLog? trace = null)
   : ICommandHandler<TestFullComboCommand, PipelineResult<int>>
{
   private int _calls;

   public int Calls => Volatile.Read(ref _calls);

   public ValueTask<PipelineResult<int>> HandleAsync(
      TestFullComboCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var count = Interlocked.Increment(ref _calls);
      trace?.Events.Enqueue("handler");

      if (command.ShouldThrow)
      {
         throw new InvalidOperationException("combo-throw");
      }

      if (command.ShouldFail)
      {
         return ValueTask.FromResult(PipelineResult<int>.Fail(PipelineError.Conflict("combo.fail", "Failed.")));
      }

      return ValueTask.FromResult(PipelineResult<int>.Ok(command.Value + count));
   }
}
