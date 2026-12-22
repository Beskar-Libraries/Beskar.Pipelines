# Troubleshooting & NativeAOT

This guide covers compile-time generator diagnostics, NativeAOT / trimming requirements, multi-assembly composition, and deterministic testing patterns.

## Compiler Diagnostics (`BP0001`-`BP0007`)

| ID | Cause | Fix |
| :--- | :--- | :--- |
| **`BP0001`** | More than one handler implements `ICommandHandler<TReq, TRes>`, `IQueryHandler<TReq, TRes>`, or `IStreamQueryHandler<TReq, TItem>` for the same request type. | Keep exactly one handler per command, query, or stream query (use `IEvent` + `IEventHandler<T>` for fan-out). |
| **`BP0002`** | `[PipelineStage]` or `[ExportPipelineStage]` is applied to an abstract class, non-2-arity generic type, wrong type-parameter order (`<TRes, TReq>`), nested inside a generic outer type, or a non-`public` exported stage. | Declare a `public` (if exported) non-abstract class `MyStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>` matching the exact arity and type parameter order. |
| **`BP0003`** | A handler class is `abstract`, open-generic, a `struct`, or inaccessible (`file`-local or `private`/`protected` nested). | Make the handler a concrete, non-generic `class` that is at least `internal` (accessible to generated code in the same assembly). |
| **`BP0004`** | A request opts into a stage whose request or response generic constraints are not satisfied (for example `[Authorize]`, `[RateLimit]`, `[Idempotent]`, `[FeatureGate]`, or `IValidatable` on a request returning plain `int` instead of `PipelineResult<int>`). | Return `PipelineResult<T>` (or a custom type implementing `IPipelineFailureFactory<TResponse>` / `IPipelineResultInspectable`) or satisfy the custom stage's generic constraints. |
| **`BP0005`** | A stateful non-record class uses `[CacheResponse]` without implementing `ICacheKeyable` or overriding `ToString()`, which would collide all instances onto one cache key. | Convert the request to a `record`, implement `ICacheKeyable`, or override `ToString()`. |
| **`BP0006`** | An `IStreamQuery<T>` declares an unsupported pipeline control (`[RateLimit]`, `[ConcurrencyLimit]`, `[PipelineTimeout]`, `[PipelineRetry]`, `[CacheResponse]`, `[Idempotent]`, `[FeatureGate]`, `[Audited]`, `[Pipeline]`, `[SkipPipelineStage]`, `[RawPipeline]`, `IValidatable`, or a custom stage attribute/interface). | Remove the unsupported control from the stream query; only `[Authorize]`, `[AllowAnonymous]`, and `[HttpEndpoint]` apply to `IStreamQuery<T>`. |
| **`BP0007`** | An `[HttpEndpoint]` request uses an empty method/route, an unsupported or unbindable parameter/required member type, conflicting `BodyMode` (such as `[FromFormParam]` combined with `BodyMode.Pipe`/`Json` or `BodyMode.None` with non-scalar required ctor parameters), unsupported stream `ResponseMode` / non-200 status, or a hybrid JSON + parameter target on a non-record class with an `init`-only / get-only property. | Use a supported scalar, enum, or concrete `ISpanParsable<T>` type; make hybrid targets `record`s or give mutated properties an accessible setter; and align `BodyMode` / `ResponseMode` with parameter attributes. |

## NativeAOT & Trimming Checklist

1. **Register every JSON request, response, and SSE item type on your `JsonSerializerContext`**:
   - `MapGeneratedPipelineEndpoints(AppJsonContext.Default)` resolves `JsonTypeInfo<T>` strictly from the supplied `JsonSerializerContext` with zero reflection.
   - `PipelineErrorResponse` is already handled by the built-in `PipelineAspNetJsonContext`; you do not need to register it.
   - For `Beskar.Pipelines.Mqtt`, register every `[DistributedEvent]` type on the `JsonSerializerContext` passed to `JsonContextMqttEventSerializer` / `UseMqttCluster(...)`.
2. **Closed-generic DI registrations are automatic**:
   - `Add<Module>PipelineHandlers()` emits explicit closed-generic registrations for built-in stages and `PipelineEventDispatch<TEvent>` so NativeAOT never invokes `Type.MakeGenericType` over value types such as `PipelineResult<T>`.
3. **Prefer `[PipelineHandler(ServiceLifetime.Singleton)]` for stateless handlers**:
   - Singleton handlers are injected directly into generated struct executors with zero per-call DI scope lookup.

## Multi-Assembly & `InternalsVisibleTo` Gotchas

* **Per-assembly adapter references**: Optional adapters (`Beskar.Pipelines.Audit`, `Beskar.Pipelines.FeatureFlags`) are discovered by `Beskar.Pipelines.Generator` at compile time per assembly. Any module assembly that declares `[Audited]` or `[FeatureGate]` requests must reference the corresponding adapter package so the generator wires those stages into that assembly's executors.
* **Cross-assembly custom stages**: Decorate shared custom stages with `[assembly: ExportPipelineStage(typeof(MyStage<,>))]` in the defining assembly and ensure the stage class is `public`.
* **Composing modules in the host**: Call `Add<Module>PipelineHandlers()` for every module assembly on the host's `IServiceCollection` (customize the prefix via `[assembly: PipelineModule("Orders")]`). Internal extension classes are prefixed by assembly name and assemblies exposing `InternalsVisibleTo` emit generic convenience aliases so a downstream friend assembly's `AddGeneratedPipelineHandlers()` / `MapGeneratedPipelineEndpoints(...)` alias wins overload resolution cleanly without `CS0121`; for multi-module composition in hosts, prefer calling each module's explicit `Add<Module>PipelineHandlers()` and `Map<Module>PipelineEndpoints(...)` methods.
* **Startup DI validation**: Enable `ValidateOnBuild = true` and `ValidateScopes = true` in tests and development hosts. If `UseBeskarAudit()` is called without `AddBeskarAudit()`, `AuditRecorderRegistrationGuard` fails fast on container build instead of failing mid-request.

## Deterministic Testing Pattern

Avoid wall-clock `Task.Delay` / `Thread.Sleep` polling in tests:

* Inject a fake `TimeProvider` via `.UseTimeProvider(fakeClock)` (and pass it to `MqttExternalEventBridge`, `MqttEventSubscriber`, and `MqttTokenRevocationSync` when constructing them directly).
* Use `InMemoryTransportContext` for transport-agnostic tests without booting Kestrel.
* For async cluster/broker delivery assertions (such as `MqttTokenRevocationSync`), wrap `InMemoryTokenRevocationStore` in a thin `ITokenRevocationStore` decorator that signals a `TaskCompletionSource` inside `Revoke(...)` instead of polling `IsRevoked(...)` in a delay loop.
