using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

[HttpEndpoint("GET", "/bind/{id}")]
public sealed record BindAllParamsQuery(
   [property: FromRouteParam("id")] Guid Id,
   [property: FromQueryParam("count")] int Count,
   [property: FromQueryParam("priority")] TestPriority Priority,
   [property: FromHeaderParam("X-Tenant")] string? Tenant,
   [property: FromCookieParam("theme")] string? Theme)
   : IQuery<PipelineResult<BindAllParamsResponse>>;
