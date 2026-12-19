using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

[FeatureGate("undefined.failopen", DefaultValue = true)]
public sealed record FailOpenDefaultQuery : IQuery<PipelineResult<string>>;
