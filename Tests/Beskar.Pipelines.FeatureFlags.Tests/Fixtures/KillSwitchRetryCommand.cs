using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

[PipelineRetry(4, 10, MaxJitterMilliseconds = 0)]
[FeatureGate("kill.retry", ErrorCode = "custom.maint", ErrorKind = PipelineErrorKind.Unavailable)]
public sealed record KillSwitchRetryCommand : ICommand<PipelineResult<int>>;
