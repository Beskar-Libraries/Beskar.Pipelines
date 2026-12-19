using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Example.AspNetCore.Requests;

[HttpEndpoint("GET", "/api/ticks/{count}", SseEventName = "tick")]
public sealed record StreamTicksQuery([property: FromRouteParam("count")] int Count)
   : IStreamQuery<LiveTickItem>;
