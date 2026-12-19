using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

[FeatureGate("dark.feature", ErrorKind = PipelineErrorKind.NotFound)]
public sealed record DarkLaunchQuery : IQuery<PipelineResult<string>>;
