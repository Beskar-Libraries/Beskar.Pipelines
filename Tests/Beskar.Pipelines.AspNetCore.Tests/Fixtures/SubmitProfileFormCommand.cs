using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

[HttpEndpoint("POST", "/forms/profile/{tenant}", SuccessStatusCode = 201)]
public sealed record SubmitProfileFormCommand(
   [property: FromRouteParam("tenant")] string Tenant,
   [property: FromFormParam("name")] string Name,
   [property: FromFormParam("age")] int Age,
   [property: FromFormParam("priority")] TestPriority Priority,
   [property: FromFormParam("bio")] string? Bio)
   : ICommand<PipelineResult<SubmitProfileFormResponse>>;
