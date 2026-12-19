using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[PipelineRetry(3, 0)]
public sealed record TestFlakyCommand(int FailuresBeforeSuccess, bool UseValidationError = false)
   : ICommand<PipelineResult<int>>;
