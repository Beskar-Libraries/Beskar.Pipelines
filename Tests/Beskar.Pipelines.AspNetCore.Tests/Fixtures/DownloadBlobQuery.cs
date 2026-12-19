using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

[HttpEndpoint("GET", "/blobs/{name}", ResponseMode = HttpResponseMode.Pipe)]
public sealed record DownloadBlobQuery([property: FromRouteParam("name")] string Name)
   : IQuery<PipelineResult<PipelineUnit>>;
