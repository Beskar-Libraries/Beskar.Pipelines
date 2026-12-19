using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.AspNetCore.Requests;

[Authorize]
[HttpEndpoint("GET", "/api/artifacts/{name}", ResponseMode = HttpResponseMode.Pipe)]
public sealed record DownloadArtifactQuery([property: FromRouteParam("name")] string Name)
   : IQuery<PipelineResult<PipelineUnit>>;
