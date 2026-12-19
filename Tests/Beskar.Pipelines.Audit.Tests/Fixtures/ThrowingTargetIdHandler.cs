using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public sealed class ThrowingTargetIdHandler : ICommandHandler<ThrowingTargetIdCommand, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      ThrowingTargetIdCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Ok(7));
}
