using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

public sealed class KillSwitchRetryHandler : ICommandHandler<KillSwitchRetryCommand, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      KillSwitchRetryCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Ok(1));
}
