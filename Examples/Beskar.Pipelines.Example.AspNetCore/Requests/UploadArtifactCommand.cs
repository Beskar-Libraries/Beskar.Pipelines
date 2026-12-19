using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.AspNetCore.Requests;

[Authorize]
[HttpEndpoint("PUT", "/api/artifacts/{name}", BodyMode = HttpBodyMode.Pipe)]
public sealed record UploadArtifactCommand([property: FromRouteParam("name")] string Name)
   : ICommand<PipelineResult<ArtifactReceipt>>;
