using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestFullComboHandler(StageTraceLog? trace = null)
   : ICommandHandler<TestFullComboCommand, PipelineResult<int>>
{
   private int _calls;
   private int _failNextCall;

   public int Calls => Volatile.Read(ref _calls);

   public bool FailNextCall
   {
      get => Volatile.Read(ref _failNextCall) != 0;
      set => Volatile.Write(ref _failNextCall, value ? 1 : 0);
   }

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

      if (command.ShouldFail || Interlocked.Exchange(ref _failNextCall, 0) != 0)
      {
         return ValueTask.FromResult(PipelineResult<int>.Fail(PipelineError.Conflict("combo.fail", "Failed.")));
      }

      return ValueTask.FromResult(PipelineResult<int>.Ok(command.Value + count));
   }
}
