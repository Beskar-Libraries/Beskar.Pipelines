using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[RawPipeline]
[Authorize(Roles = ["admin"])]
public sealed record TestRawAuthorizedQuery : IQuery<PipelineResult<string>>;
