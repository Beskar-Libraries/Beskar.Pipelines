using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestThrowingHandler : ICommandHandler<TestThrowingCommand, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      TestThrowingCommand command,
      PipelineContext context,
      CancellationToken ct)
      => throw new InvalidOperationException(command.Message);
}
