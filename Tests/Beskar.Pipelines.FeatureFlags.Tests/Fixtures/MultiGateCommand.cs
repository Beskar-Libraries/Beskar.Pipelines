using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

[FeatureGate("gate.a")]
[FeatureGate("gate.b", RetryAfterSeconds = 45)]
public sealed record MultiGateCommand : ICommand<PipelineResult<int>>;
