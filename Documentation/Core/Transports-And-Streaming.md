# Transports & Streaming

Handlers and stages never depend on `HttpContext`, sockets, or broker SDKs directly. Everything flows through `ITransportContext` and optional zero-allocation capability interfaces resolved via `TryGetFeature<TFeature>()`.

## Capability Interfaces

| Capability | Purpose | Built-In Implementations |
| :--- | :--- | :--- |
| `ITransportContext` | Request/response metadata, `CorrelationId`, `RemoteAddress`, `TransportName` | `InMemoryTransportContext`, `AspNetTransportContext`, `WebSocketTransportContext` |
| `ICookieTransport` | Read, set (`CookieSpec`), and delete cookies | `InMemoryTransportContext`, `AspNetTransportContext` |
| `IInputPipeTransport` | Zero-copy `PipeReader` for incoming payloads (`ContentType`, `ContentLength`) | `InMemoryTransportContext`, `AspNetTransportContext`, `WebSocketTransportContext` |
| `IOutputPipeTransport` | Zero-copy `PipeWriter` + `SetContentType(...)` for outgoing streams | `InMemoryTransportContext`, `AspNetTransportContext`, `WebSocketTransportContext` |
| `IStreamPushTransport` | Named server-push frames (`PushAsync`) | `InMemoryTransportContext`, `WebSocketTransportContext` |
| `IFormTransport` | Parsed form fields (`TryGetFormField`) and uploaded `FormFilePart` files (`Files`) | `InMemoryTransportContext`, `AspNetTransportContext` |

## Zero-Copy `System.IO.Pipelines` Handler

The same handler streams directly from Kestrel `Request.BodyReader`, a `WebSocket`, or an in-memory `Pipe`:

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

## WebSockets & In-Memory Testing

* **`WebSocketTransportContext`**: Adapts `System.Net.WebSockets.WebSocket` to `ITransportContext`, `IInputPipeTransport`, `IOutputPipeTransport`, and `IStreamPushTransport`, allowing existing auth, validation, rate-limit, and streaming handlers to run unchanged over WebSockets. When a live `pushCallback` is provided, frames are forwarded without buffering in `PushedFrames` unless `recordPushedFrames: true` is passed.
* **`InMemoryTransportContext`**: Reusable test/CLI transport with fluent `.WithMetadata(...)`, `.WithCookie(...)`, `.WithFormField(...)`, `.WithFormFile(...)`, `.WithInputPipe(...)`, `.WithOutputPipe(...)`, and `.Reset()` helpers.
