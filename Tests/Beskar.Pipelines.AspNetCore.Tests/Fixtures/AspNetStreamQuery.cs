using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

[HttpEndpoint("GET", "/events/{count}", SseEventName = "ping")]
public sealed record AspNetStreamQuery([property: FromRouteParam("count")] int Count) : IStreamQuery<int>;
