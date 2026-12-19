using Beskar.FeatureFlags.Contracts.Models;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;
using Beskar.Pipelines.FeatureFlags.Interfaces;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

[FeatureGate("contrib.flag")]
public sealed record NullContributorCommand : ICommand<PipelineResult<int>>, IFeatureFlagContextContributor
{
   public FlagContext EnrichFlagContext(FlagContext current, PipelineContext context)
      => null!;
}
