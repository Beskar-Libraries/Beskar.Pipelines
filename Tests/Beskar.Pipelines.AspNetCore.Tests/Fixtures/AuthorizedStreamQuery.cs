using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

[Authorize(Roles = ["admin"])]
[HttpEndpoint("GET", "/secure-events/{n}", SseEventName = "sec")]
public sealed record AuthorizedStreamQuery([property: FromRouteParam("n")] int Count) : IStreamQuery<string>;
