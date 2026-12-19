using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

[Authorize]
[HttpEndpoint("PUT", "/blobs/{name}", BodyMode = HttpBodyMode.Pipe)]
public sealed record UploadBlobCommand([property: FromRouteParam("name")] string Name)
   : ICommand<PipelineResult<long>>;
