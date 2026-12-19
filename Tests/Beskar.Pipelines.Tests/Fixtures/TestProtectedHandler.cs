using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestProtectedHandler : ICommandHandler<TestProtectedCommand, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      TestProtectedCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Ok(command.Amount * 2));
}
