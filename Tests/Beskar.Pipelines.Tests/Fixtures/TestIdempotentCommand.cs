using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[Idempotent(60, RequireKey = true)]
public sealed record TestIdempotentCommand(bool FailTransiently) : ICommand<PipelineResult<int>>;
