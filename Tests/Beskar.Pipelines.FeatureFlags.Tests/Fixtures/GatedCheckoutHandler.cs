using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

public sealed class GatedCheckoutHandler : ICommandHandler<GatedCheckoutCommand, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      GatedCheckoutCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok($"ok:{context.UserId}:{command.PlanTier}"));
}
