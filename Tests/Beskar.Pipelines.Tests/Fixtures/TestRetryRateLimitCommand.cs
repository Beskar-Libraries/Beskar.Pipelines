using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[RateLimit("retry-rl", 1, 60)]
[PipelineRetry(3, 0)]
public sealed record TestRetryRateLimitCommand(int FailCount) : ICommand<PipelineResult<int>>;
