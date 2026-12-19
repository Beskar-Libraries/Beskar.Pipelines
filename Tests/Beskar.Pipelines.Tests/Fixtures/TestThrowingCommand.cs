using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed record TestThrowingCommand(string Message) : ICommand<PipelineResult<int>>;
