using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestAnonymousHandler : ICommandHandler<TestAnonymousCommand, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      TestAnonymousCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok($"anon:{command.Input}:{context.Language}"));
}
