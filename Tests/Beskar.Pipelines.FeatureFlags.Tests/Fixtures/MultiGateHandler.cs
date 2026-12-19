using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

public sealed class MultiGateHandler : ICommandHandler<MultiGateCommand, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      MultiGateCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Ok(100));
}
