using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.AspNetCore.Requests;

[RawPipeline]
[HttpEndpoint("GET", "/api/ping")]
public sealed record PingQuery : IQuery<PipelineResult<PingResponse>>;
