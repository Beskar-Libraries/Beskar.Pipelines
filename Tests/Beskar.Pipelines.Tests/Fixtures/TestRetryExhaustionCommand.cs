using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[PipelineRetry(3, 50, MaxJitterMilliseconds = 0)]
public sealed record TestRetryExhaustionCommand(string Mode) : ICommand<PipelineResult<int>>;
