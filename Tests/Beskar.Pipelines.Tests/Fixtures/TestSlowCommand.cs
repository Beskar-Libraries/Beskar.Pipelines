using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[PipelineTimeout(50)]
public sealed record TestSlowCommand(TaskCompletionSource Gate) : ICommand<PipelineResult<string>>;
