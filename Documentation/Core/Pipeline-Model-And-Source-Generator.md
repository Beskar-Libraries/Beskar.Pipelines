# Pipeline Model & Source Generator

`Beskar.Pipelines` compiles every handler's stage chain into a sealed struct-continuation executor (`__Exec_N`) at build time - zero runtime reflection, zero delegate chains, and zero overhead for stages a request does not opt into.

## Request & Handler Contracts

| Contract | Handler | Dispatch Method |
| :--- | :--- | :--- |
| `ICommand<TResponse>` | `ICommandHandler<TCommand, TResponse>` | `dispatcher.SendAsync(cmd, transport, ct)` |
| `IQuery<TResponse>` | `IQueryHandler<TQuery, TResponse>` | `dispatcher.SendAsync(query, transport, ct)` |
| `IStreamQuery<TItem>` | `IStreamQueryHandler<TQuery, TItem>` | `dispatcher.StreamAsync(query, transport, ct)` |
| `IEvent` | `IEventHandler<TEvent>` (0..N handlers) | `dispatcher.PublishAsync` / `PublishParallelAsync` |

Mark stateless handlers with `[PipelineHandler(ServiceLifetime.Singleton)]` to inject them directly into `__Exec_N` with zero per-call DI lookup (default is `Scoped`).

## Named, Raw & Custom Pipelines

* `[Pipeline("admin")]` assigns a request to a named pipeline (default `"default"`). Stages restrict scope via `[PipelineStage(order, Pipelines = ["admin"])]` or `ExcludedPipelines = ["public"]`.
* `[RawPipeline]` strips all default global stages (`Metrics`, `Correlation`, `Language`, `ExceptionHandling`) while still honoring explicitly opted-in attributes/interfaces - useful for ultra-low-latency probes (`~41 ns / 0 B`).
* `[SkipPipelineStage(typeof(RateLimitStage<,>))]` excludes a single stage for one request at compile time.

## Custom Stages & Lifetimes

Declare an open-generic class implementing `IPipelineStage<TRequest, TResponse>` with `[PipelineStage(order)]`. The source generator discovers and registers it automatically:

* Defaults to `ServiceLifetime.Singleton` (injected into `__Exec_N` with zero per-call DI lookup).
* Set `Lifetime = ServiceLifetime.Scoped` (or `Transient`) when injecting per-request services such as an EF Core `DbContext` so the stage shares the exact same request scope as the handler.
* Any stage can also resolve per-request services via `context.RequestServices`.
* To share custom stages across assemblies in a modular monolith, declare `[assembly: ExportPipelineStage(typeof(MyStage<,>))]` in the defining assembly.

```csharp
[assembly: ExportPipelineStage(typeof(DbTransactionStage<,>))]

[PipelineStage(150, Lifetime = ServiceLifetime.Scoped)]
public sealed class DbTransactionStage<TRequest, TResponse>(AppDbContext db)
   : IPipelineStage<TRequest, TResponse>
{
   public async ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
      var response = await next.InvokeAsync(request, context, ct).ConfigureAwait(false);

      if (response is not IPipelineResultInspectable inspectable || !inspectable.TryGetError(out _))
      {
         await tx.CommitAsync(ct).ConfigureAwait(false);
      }

      return response;
   }
}
```

## Event Fan-Out

Declare an `IEvent` record and implement `IEventHandler<TEvent>` across as many handlers as needed (within one assembly or across modules). The source generator emits a compile-time `IPipelineEventInvoker<TEvent>` per assembly with zero reflection on dispatch:

```csharp
public sealed record OrderPlacedEvent(string OrderId, string Sku, decimal Total) : IEvent;

internal sealed class OrderMetricsHandler : IEventHandler<OrderPlacedEvent>
{
   public ValueTask HandleAsync(OrderPlacedEvent domainEvent, PipelineContext context, CancellationToken ct)
   {
      // Record metrics
      return ValueTask.CompletedTask;
   }
}

internal sealed class BillingInvoiceHandler : IEventHandler<OrderPlacedEvent>
{
   public ValueTask HandleAsync(OrderPlacedEvent domainEvent, PipelineContext context, CancellationToken ct)
   {
      // Queue invoice draft
      return ValueTask.CompletedTask;
   }
}

// Inside a command handler:
var placedEvent = new OrderPlacedEvent(receipt.OrderId, receipt.Sku, receipt.Total);

// Sequential fan-out to all registered handlers (+ EventBridge if configured):
await dispatcher.PublishAsync(placedEvent, context, ct).ConfigureAwait(false);

// Concurrent fan-out to all registered handlers at once:
await dispatcher.PublishParallelAsync(placedEvent, context, ct).ConfigureAwait(false);
```

* Annotate an event with `[DistributedEvent("orders/placed")]` to also forward it over an optional `IExternalEventBridge` (such as `Beskar.Pipelines.Mqtt`).
* Handlers from every loaded module assembly are aggregated automatically without duplicating external bridge publishes.

## Multi-Assembly Modular Monoliths

Each assembly with handlers emits public, assembly-named extensions alongside its internal `AddGeneratedPipelineHandlers()` / `MapGeneratedPipelineEndpoints()` aliases so a host assembly can compose multiple modules cleanly with zero naming collisions. By default the prefix is sanitized from `<AssemblyName>`, or can be customized via `[assembly: PipelineModule("Orders")]`:

```csharp
// Optional override inside MyCompany.Platform.Orders.csproj
[assembly: PipelineModule("Orders")]

// Host Program.cs
builder.Services
   .AddBeskarPipelines()
   .AddOrdersPipelineHandlers()
   .AddBillingModulePipelineHandlers()
   .AddGeneratedPipelineHandlers();

app.MapOrdersPipelineEndpoints(OrdersJsonContext.Default);
app.MapBillingModulePipelineEndpoints(BillingJsonContext.Default);
```

* Public commands/queries/stream queries emit `public` `SendAsync`/`StreamAsync` extensions even when their handler classes remain `internal`.
* Internal requests stay in the assembly's `internal` extension class (no `CS0051`).
* `dispatcher.PublishAsync` / `PublishParallelAsync` aggregate compile-time `IPipelineEventInvoker<TEvent>` registrations across every loaded assembly and deduplicate `[DistributedEvent]` bridge publishes automatically.

## Generated Output & Diagnostics

`Beskar.Pipelines.Generator` (`netstandard2.0`, self-contained) emits:
* `<Assembly>PipelineDispatcherExtensions` (public for public contracts; `GeneratedPipelineDispatcherExtensions` for internal contracts) + compiled struct-continuation executors and `IPipelineEventInvoker<TEvent>` classes.
* `<Assembly>PipelineBuilderExtensions.Add<Assembly>PipelineHandlers()` + internal `AddGeneratedPipelineHandlers()` alias.
* `<Assembly>PipelineEndpointRouteBuilderExtensions.Map<Assembly>PipelineEndpoints(...)` + internal `MapGeneratedPipelineEndpoints(...)` alias when `Beskar.Pipelines.AspNetCore` is referenced and `[HttpEndpoint]` attributes are present.

| Diagnostic | Meaning |
| :--- | :--- |
| `BP0001` | Duplicate command, query, or stream handler registered for the same request type. |
| `BP0002` | `[PipelineStage]` applied to a type that is abstract, wrong arity, or does not implement `IPipelineStage<,>`. |
| `BP0003` | Handler class is abstract or open-generic. |
| `BP0004` | Request opts into a stage whose response constraint (e.g. `IPipelineFailureFactory<T>`) is not satisfied by `TResponse`. |
| `BP0005` | Cached non-record stateful request lacks `ICacheKeyable` or `override ToString()`, risking cross-request cache collisions. |
| `BP0006` | `IStreamQuery<T>` declares an unsupported pipeline control (such as `[RateLimit]`, `[ConcurrencyLimit]`, `[Audited]`, `[FeatureGate]`, or `IValidatable`); only `[Authorize]`, `[AllowAnonymous]`, and `[HttpEndpoint]` apply to streams. |
