using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[Pipeline("public")]
public sealed record TestPublicPipelineQuery(string Echo) : IQuery<PipelineResult<string>>;
