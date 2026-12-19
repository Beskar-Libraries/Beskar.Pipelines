using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[PipelineRetry(4, 10, MaxJitterMilliseconds = 0)]
[ConcurrencyLimit("retry-bh", 1)]
public sealed record TestRetryBulkheadCommand(
   TaskCompletionSource? Started = null,
   TaskCompletionSource? Release = null) : ICommand<PipelineResult<int>>;
