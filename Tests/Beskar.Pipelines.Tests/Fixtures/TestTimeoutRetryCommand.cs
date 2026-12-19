using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[PipelineTimeout(50)]
[PipelineRetry(5, 100)]
public sealed record TestTimeoutRetryCommand : ICommand<PipelineResult<int>>;
