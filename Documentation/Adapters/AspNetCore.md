# ASP.NET Core Adapter (`Beskar.Pipelines.AspNetCore`)

`Beskar.Pipelines.AspNetCore` bridges Kestrel's `HttpContext` directly into compiled `Beskar.Pipelines` handlers without ASP.NET Core MVC, controllers, model binding reflection, or auth middleware.

## Declarative `[HttpEndpoint]` Mapping

Decorate commands, queries, or stream queries with `[HttpEndpoint]` and call `MapGeneratedPipelineEndpoints` once at startup:

```csharp
[Authorize(Roles = ["member", "admin"])]
[Idempotent(300, RequireKey = true)]
[HttpEndpoint("POST", "/api/orders", SuccessStatusCode = 201)]
public sealed record CreateOrderCommand(string Sku, int Quantity)
   : ICommand<PipelineResult<OrderResponse>>;

[Authorize]
[HttpEndpoint("GET", "/api/profile")]
public sealed record GetProfileQuery(
   [property: FromQueryParam("includeRoles")] bool IncludeRoles = true,
   [property: FromHeaderParam("X-Client-App")] string? ClientApp = null)
   : IQuery<PipelineResult<ProfileResponse>>;

// Program.cs
app.MapGeneratedPipelineEndpoints(AppJsonContext.Default);
```

## On-Demand Parameter Binding

Parameters are only read from `HttpContext` when annotated, supporting `string`, `bool`, `int`, `long`, `double`, `decimal`, `Guid`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, nullable variants, and defined enums using `CultureInfo.InvariantCulture`:

* `[FromRouteParam("name")]` - route parameter
* `[FromQueryParam("name")]` - query string value
* `[FromHeaderParam("name")]` - request header
* `[FromCookieParam("name")]` - request cookie
* `[FromFormParam("name")]` - form field (`application/x-www-form-urlencoded` or `multipart/form-data`); automatically enables form reading and attaches uploaded files to `IFormTransport`

## Form Data & Multipart Uploads

Use `[FromFormParam]` or `BodyMode = HttpBodyMode.Form` to read URL-encoded or multipart forms without reflection and access uploaded files through `IFormTransport`:

```csharp
[Authorize]
[HttpEndpoint("POST", "/api/avatars", BodyMode = HttpBodyMode.Form)]
public sealed record UploadAvatarCommand([property: FromFormParam("title")] string Title)
   : ICommand<PipelineResult<long>>;
```

## Streaming & Server-Sent Events

* **Raw Upload (`BodyMode = HttpBodyMode.Pipe`)**: Leaves `HttpContext.Request.BodyReader` untouched for zero-copy reading via `IInputPipeTransport`.
* **Raw Download (`ResponseMode = HttpResponseMode.Pipe`)**: Handler writes directly to `HttpContext.Response.BodyWriter` via `IOutputPipeTransport`; pre-stream pipeline failures still emit JSON error responses.
* **SSE (`IStreamQuery<T>`)**: Automatically streams `text/event-stream` directly into `Response.BodyWriter` with `Cache-Control: no-cache, no-store` using a single reusable `Utf8JsonWriter` and configurable `SseEventName`. Streams decorated with `[Authorize]` enforce authentication and role/scope checks before parameter binding or opening `text/event-stream`, returning `401`/`403` JSON on failure. Unhandled exceptions before the first frame are observed via `IPipelineExceptionObserver` and shielded into a `500` JSON error; mid-stream failures notify the observer and abort cleanly without leaking raw exception details.

## Pooled Transport & Error Status Mapping

Generated endpoints rent `AspNetTransportContext` from `AspNetTransportPool.Shared` (`168 ns / 0 B` end-to-end). `PipelineErrorKind` maps automatically to HTTP status codes:

| `PipelineErrorKind` | HTTP Status | Extra Headers |
| :--- | ---: | :--- |
| `Validation` | `400` | - |
| `Unauthorized` | `401` | - |
| `Forbidden` | `403` | - |
| `NotFound` | `404` | - |
| `Conflict` | `409` | - |
| `RateLimited` | `429` | `Retry-After` |
| `Unavailable` | `503` | `Retry-After` (when set) |
| `Unexpected` | `500` | - |
