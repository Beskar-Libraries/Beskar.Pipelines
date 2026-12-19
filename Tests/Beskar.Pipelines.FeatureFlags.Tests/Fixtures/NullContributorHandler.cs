using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

public sealed class NullContributorHandler : ICommandHandler<NullContributorCommand, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      NullContributorCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Ok(42));
}
