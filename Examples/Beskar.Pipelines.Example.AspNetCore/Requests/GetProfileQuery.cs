using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.AspNetCore.Requests;

[Authorize]
[CacheResponse(30, VaryByLanguage = true, VaryByPrincipal = true)]
[HttpEndpoint("GET", "/api/profile")]
public sealed record GetProfileQuery(
   [property: FromQueryParam("includeRoles")] bool IncludeRoles = true,
   [property: FromHeaderParam("X-Client-App")] string? ClientApp = null)
   : IQuery<PipelineResult<ProfileResponse>>;
