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

* **Pre-binding authentication**: On endpoints decorated with `[Authorize]` (without `[AllowAnonymous]`), generated routes enforce authentication, cookie CSRF rules, and role/scope checks **before** reading JSON bodies, multipart forms, or binding parameters, returning `401`/`403` JSON errors immediately and notifying `IPipelineAuthorizationFailureObserver` (used by `Beskar.Pipelines.Audit`).
* **JSON MIME enforcement**: JSON body endpoints require `application/json` (or `+json` media types via `HasJsonContentType()`), returning `400` (`http.json_required`) otherwise to block preflight-free form CSRF submissions.
* **Status code defaults**: When `SuccessStatusCode` is left at `0`, successful responses emit `200 OK`, or `204 No Content` for `PipelineUnit` / `PipelineResult<PipelineUnit>`. Bodyless status codes (`204`, `205`, `304`) never write a response payload.

## `HttpBodyMode` & `HttpResponseMode`

| Enum | Value | Behavior |
| :--- | :--- | :--- |
| **`HttpBodyMode`** | `Auto` *(default)* | Uses `Form` when any `[FromFormParam]` is present; otherwise `Json` for `POST`/`PUT`/`PATCH` (unless all members are bound from route/query/header/cookie) and `None` for `GET`/`DELETE`/`HEAD`. |
| **`HttpBodyMode`** | `None` | Never reads the request body; binds request properties/parameters from route, query, header, or cookie values. |
| **`HttpBodyMode`** | `Json` | Deserializes the JSON body via source-generated `JsonSerializerContext`, then overlays any `[FromRouteParam]`/`[FromQueryParam]`/`[FromHeaderParam]`/`[FromCookieParam]` properties. |
| **`HttpBodyMode`** | `Pipe` | Leaves `HttpContext.Request.BodyReader` untouched for zero-copy streaming via `IInputPipeTransport`. |
| **`HttpBodyMode`** | `Form` | Reads `application/x-www-form-urlencoded` or `multipart/form-data` and attaches uploaded files to `IFormTransport`. |
| **`HttpResponseMode`** | `Json` *(default)* | Serializes the response value via `JsonSerializerContext` (or writes `204` for `PipelineUnit`). |
| **`HttpResponseMode`** | `Pipe` | Handler writes directly to `HttpContext.Response.BodyWriter` via `IOutputPipeTransport`; pre-stream pipeline failures still emit JSON error responses. |

## On-Demand Parameter Binding

Parameters are only read from `HttpContext` when annotated (or inferred on property-based `GET`/`DELETE` requests), using `CultureInfo.InvariantCulture`:

* **Supported types**: `string`, `bool`, `byte`, `short`, `int`, `long`, `float` (finite only), `double` (finite only), `decimal` (invariant without thousands separators), `char`, `Guid`, `DateTimeOffset` (offsetless ISO-8601 defaults to UTC), `DateOnly`, `TimeOnly`, `TimeSpan`, defined enums (including `[Flags]` combinations), nullable variants, and any concrete `ISpanParsable<T>` type (such as `IPAddress`, `IPNetwork`, or `Beskar.Memory` `[TypeSafeId]` structs). Unsupported types or invalid binding combinations fail at compile time with **`BP0007`**.
* **Binding attributes**:
  * `[FromRouteParam("name")]` - route parameter (also supports route constraints such as `{id:int}` and `{**path}`)
  * `[FromQueryParam("name")]` - query string value
  * `[FromHeaderParam("name")]` - request header
  * `[FromCookieParam("name")]` - request cookie
  * `[FromFormParam("name")]` - form field (`application/x-www-form-urlencoded` or `multipart/form-data`); automatically enables form reading and attaches uploaded files to `IFormTransport`

> [!NOTE]
> Parameter and body parsing errors (such as `http.invalid_parameter`, `http.json_required`, `http.body_required`, `http.invalid_json`, `http.invalid_body`, `http.form_required`, `http.invalid_form`) return a `400 Bad Request` JSON `PipelineErrorResponse` directly from `PipelineHttpBindingHelper` before pipeline stage execution (these wire-level binding messages are fixed English strings rather than localized stage errors).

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
* **SSE (`IStreamQuery<T>`)**: Streams `text/event-stream; charset=utf-8` with `Cache-Control: no-cache, no-store` directly into `Response.BodyWriter` using a single reusable compact (non-indented) `Utf8JsonWriter` and configurable `SseEventName`. Streams decorated with `[Authorize]` enforce authentication and role/scope checks before parameter binding or starting the stream, returning `401`/`403` JSON on failure. Unhandled exceptions before the first frame are observed via `IPipelineExceptionObserver` and shielded into a `500` JSON error; mid-stream failures notify the observer and abort cleanly without leaking raw exception details.

## NativeAOT `JsonSerializerContext` Requirements

Register every JSON request, response, and SSE item type used by `[HttpEndpoint]` on your source-generated `JsonSerializerContext` passed to `MapGeneratedPipelineEndpoints(AppJsonContext.Default)`. Error payloads are serialized automatically by the built-in `PipelineAspNetJsonContext` using `PipelineErrorResponse`:

```json
{
   "code": "ratelimit.exceeded",
   "message": "Too many requests. Please try again shortly.",
   "kind": "RateLimited",
   "status": 429,
   "correlationId": "a1b2c3d4e5f60708",
   "retryAfterSeconds": 15
}
```

## Manual Endpoint Helpers & Pooled Transport

Generated endpoints rent `AspNetTransportContext` from `AspNetTransportPool.Shared` (`168 ns / 0 B` end-to-end) with generation-token ABA lease protection (`AspNetTransportLease`). You can also invoke pipelines manually from Minimal APIs or middleware:

```csharp
app.MapGet("/custom/orders/{id:int}", (RequestDelegate)(async http =>
{
   var dispatcher = http.RequestServices.GetRequiredService<IPipelineDispatcher>();
   var id = int.Parse(http.Request.RouteValues["id"]!.ToString()!, CultureInfo.InvariantCulture);

   using var lease = http.RentPipelineTransport();
   var result = await dispatcher.SendAsync(new GetOrderQuery(id), lease.Transport, http.RequestAborted);
   await http.WritePipelineResultAsync(result, AppJsonContext.Default.OrderDto, ct: http.RequestAborted);
}));
```

Available `HttpContext` extensions: `ToPipelineTransport()`, `RentPipelineTransport()`, `WritePipelineResultAsync(...)`, `WritePipelineUnitResultAsync(...)`, `WritePipelineErrorAsync(...)`, and `WriteServerSentEventsAsync(...)`.

## Error Status Mapping

`PipelineErrorKind` maps automatically to HTTP status codes. `Retry-After` is emitted strictly on `429` and `503` responses when `RetryAfterSeconds > 0`:

| `PipelineErrorKind` | HTTP Status | Extra Headers |
| :--- | ---: | :--- |
| `Validation` | `400` | - |
| `Unauthorized` | `401` | - |
| `Forbidden` | `403` | - |
| `NotFound` | `404` | - |
| `Conflict` | `409` | - |
| `RateLimited` | `429` | `Retry-After` (when `> 0`) |
| `Unavailable` | `503` | `Retry-After` (when `> 0`) |
| `Unexpected` | `500` | - |
