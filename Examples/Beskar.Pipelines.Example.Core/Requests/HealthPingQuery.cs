using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.Core.Requests;

[RawPipeline]
public sealed record HealthPingQuery : IQuery<PipelineResult<string>>;
