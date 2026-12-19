using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestKeyableIdempotentHandler : ICommandHandler<TestKeyableIdempotentCommand, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      TestKeyableIdempotentCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok(command.GetCacheKey()));
}
