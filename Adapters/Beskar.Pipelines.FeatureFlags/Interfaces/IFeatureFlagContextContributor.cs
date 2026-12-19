using Beskar.FeatureFlags.Contracts.Models;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.FeatureFlags.Interfaces;

/// <summary>
/// Optional zero-reflection contract allowing a pipeline request to enrich the <see cref="FlagContext"/> evaluated by <see cref="Stages.FeatureGateStage{TRequest, TResponse}"/>.
/// </summary>
public interface IFeatureFlagContextContributor
{
   /// <summary>Returns an enriched <see cref="FlagContext"/> incorporating request-specific targeting attributes.</summary>
   public FlagContext EnrichFlagContext(FlagContext current, PipelineContext pipelineContext);
}
