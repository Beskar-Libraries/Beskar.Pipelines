using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[Pipeline("uow")]
public sealed record TestUnitOfWorkCommand(bool ShouldFail = false) : ICommand<PipelineResult<Guid>>;
