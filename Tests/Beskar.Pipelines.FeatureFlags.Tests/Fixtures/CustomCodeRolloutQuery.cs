using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

[Authorize]
[FeatureGate("rollout.half", ErrorCode = "custom.beta_closed")]
[RateLimit("ff-rate", 2, 60)]
public sealed record CustomCodeRolloutQuery : IQuery<PipelineResult<string>>;
