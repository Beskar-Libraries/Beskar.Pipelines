using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestSlowHandler : ICommandHandler<TestSlowCommand, PipelineResult<string>>
{
   public async ValueTask<PipelineResult<string>> HandleAsync(
      TestSlowCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      await command.Gate.Task.WaitAsync(ct).ConfigureAwait(false);
      return PipelineResult<string>.Ok("completed");
   }
}
