using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

[FeatureGate("z.flag", Order = 1)]
[FeatureGate("a.flag", Order = 2)]
[FeatureGate("b.flag", Order = 1)]
public sealed record OrderedMultiGateCommand : ICommand<PipelineResult<int>>;
