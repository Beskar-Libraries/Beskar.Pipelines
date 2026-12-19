using Beskar.FeatureFlags.Contracts.Models;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;
using Beskar.Pipelines.FeatureFlags.Interfaces;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

[Authorize]
[FeatureGate("checkout.v2")]
public sealed record GatedCheckoutCommand(string PlanTier)
   : ICommand<PipelineResult<string>>, IFeatureFlagContextContributor
{
   public FlagContext EnrichFlagContext(FlagContext current, PipelineContext pipelineContext)
      => current.WithAttribute("plan", PlanTier);
}
