# Transports & Streaming

Handlers and stages never depend on `HttpContext`, sockets, or broker SDKs directly. Everything flows through `ITransportContext` and optional zero-allocation capability interfaces resolved via `TryGetFeature<TFeature>()`.

## Capability Interfaces

| Capability | Purpose | Built-In Implementations |
| :--- | :--- | :--- |
| `ITransportContext` | Request/response metadata, `CorrelationId`, `RemoteAddress`, `TransportName` | `InMemoryTransportContext`, `RawHttpTransportContext`, `AspNetTransportContext`, `WebSocketTransportContext` |
| `ICookieTransport` | Read, set (`CookieSpec`), and delete cookies | `InMemoryTransportContext`, `RawHttpTransportContext`, `AspNetTransportContext` |
| `IHttpRequestMetadata` | `HttpMethod`, `Scheme`, `Host` (enables cookie CSRF enforcement) | `InMemoryTransportContext`, `RawHttpTransportContext`, `AspNetTransportContext` |
| `IInputPipeTransport` | Zero-copy `PipeReader` for incoming payloads (`ContentType`, `ContentLength`) | `InMemoryTransportContext`, `RawHttpTransportContext`, `AspNetTransportContext`, `WebSocketTransportContext` |
| `IOutputPipeTransport` | Zero-copy `PipeWriter` + `SetContentType(...)` for outgoing streams | `InMemoryTransportContext`, `RawHttpTransportContext`, `AspNetTransportContext`, `WebSocketTransportContext` |
| `IStreamPushTransport` | Named server-push frames (`PushAsync`) | `InMemoryTransportContext`, `WebSocketTransportContext` |
| `IFormTransport` | Parsed form fields (`TryGetFormField`) and uploaded `FormFilePart` files (`Files`) | `InMemoryTransportContext`, `AspNetTransportContext` |

## Zero-Copy `System.IO.Pipelines` Handler

The same handler streams directly from Kestrel `Request.BodyReader`, a raw HTTP socket pipe, a WebSocket pipe, or an in-memory `Pipe`:

```csharp
public async ValueTask<PipelineResult<long>> HandleAsync(
   UploadCommand command,
   PipelineContext context,
   CancellationToken ct)
{
   if (!context.Transport.TryGetFeature<IInputPipeTransport>(out var input))
   {
      return PipelineResult<long>.Fail(PipelineError.Validation("upload.no_pipe", "Missing stream."));
   }

   long total = 0;

   while (true)
   {
      var read = await input.InputPipe.ReadAsync(ct).ConfigureAwait(false);
      total += read.Buffer.Length;
      input.InputPipe.AdvanceTo(read.Buffer.End);

      if (read.IsCompleted)
      {
         break;
      }
   }

   return PipelineResult<long>.Ok(total);
}
```

## Raw HTTP Transport & Cookie Formatting

* **`RawHttpTransportContext`**: Poolable raw HTTP transport (`TransportName = "raw-http"`) with zero ASP.NET Core dependencies. Implements `ITransportContext`, `ICookieTransport`, `IHttpRequestMetadata`, `IInputPipeTransport`, and `IOutputPipeTransport` with CRLF header validation on every response header and `Set-Cookie` emission. Ideal for custom TCP/HTTP servers, proxies, or embedded hosts.
* **`RawHttpCookieFormatter`**: Span-based RFC 6265 `Cookie` header parser (`TryFindCookie`) and `Set-Cookie` / delete-cookie formatter (`FormatSetCookie`, `FormatDeleteCookie`). Validates cookie names against RFC 9110 token characters, values against RFC 6265 cookie-octets, rejects `SameSite=None` without `Secure=true`, and enforces `__Secure-` / `__Host-` prefix invariants.
* **`CookieSpec` & `CookieSameSite`**: Use `CookieSpec.Default`, `CookieSpec.SecureSession(maxAge, secure: true)` (`HttpOnly = true`, `SameSite = Lax`, `Path = "/"`), or `CookieSpec.Preference(maxAge, secure: true)` (`HttpOnly = false`, `SameSite = Lax`). Passing `default(CookieSpec)` automatically normalizes to `CookieSpec.Default` so security flags are never stripped accidentally.

## WebSockets (`WebSocketTransportContext`)

`WebSocketTransportContext` is a framework-agnostic WebSocket envelope transport implementing `ITransportContext`, `IStreamPushTransport`, `IInputPipeTransport`, and `IOutputPipeTransport` (without post-upgrade cookies). Rather than taking `System.Net.WebSockets.WebSocket` directly, it accepts a `pushCallback` delegate and optional `PipeReader`/`PipeWriter` so you can bridge any WebSocket library (such as `Beskar.WebSockets` or `System.Net.WebSockets`) cleanly:

```csharp
var wsTransport = new WebSocketTransportContext(
   remoteAddress: remoteIp,
   correlationId: frameCorrelationId,
   pushCallback: async (eventName, payload, token) =>
   {
      await socketAdapter.SendFrameAsync(eventName, payload, token).ConfigureAwait(false);
   })
   .WithRequestMetadata("Authorization", $"Bearer {sessionToken}")
   .WithPipes(inputPipe: frameReader, outputPipe: frameWriter);

var result = await dispatcher.SendAsync(new SubscribeTickerCommand("BTC"), wsTransport, ct);
```

When a live `pushCallback` is supplied, `recordPushedFrames` defaults to `false` so pushed frames are streamed directly without buffering in `PushedFrames` (pass `recordPushedFrames: true` in tests when you want to inspect frames alongside a callback).

## In-Memory Testing (`InMemoryTransportContext`)

`InMemoryTransportContext` is a reusable test/CLI transport with fluent `.WithMetadata(...)`, `.WithCookie(...)`, `.WithHttpRequest(method, scheme, host)`, `.WithFormField(...)`, `.WithFormFile(...)`, `.WithInputPipe(...)`, `.WithOutputPipe(...)`, and `.Reset()` helpers.
