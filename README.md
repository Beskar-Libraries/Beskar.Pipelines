<p align="center">
   <img src="https://raw.githubusercontent.com/Beskar-Libraries/Beskar.Pipelines/main/Resources/banner.png" alt="Beskar.Pipelines" width="100%" />
</p>
<p align="center">
   Fast, <code>.NET 11</code> native, compile-time struct-continuation command, query, streaming &amp; event pipeline engine.<br/>
   Built for modern <code>C#</code> with zero-reflection source generation, HMAC-SHA256 auth, localization, rate limiting, idempotency, response caching, resilience, zero-copy <code>System.IO.Pipelines</code> streaming, declarative ASP.NET Core endpoints, MQTT v5.0 cluster bridging, <code>Beskar.Audit</code> trails, and <code>Beskar.FeatureFlags</code> gating.<br/>
   Transport-agnostic and NativeAOT-ready from single binary to multi-node cluster.<br/><br/>
   <a href="#about">About</a>
   ·
   <a href="#nuget-packages-overview">NuGet Packages</a>
   ·
   <a href="#quick-start">Quick Start</a>
   ·
   <a href="#roslyn-source-generator">Source Generator</a>
   ·
   <a href="#stages--adapters-overview">Stages &amp; Adapters</a>
   ·
   <a href="#examples">Examples</a>
   ·
   <a href="#documentation">Documentation</a>
   ·
   <a href="#performance-benchmarks">Performance</a>
</p>
<br/>

---
<br/>

![.NET 11](https://img.shields.io/badge/.NET-11.0-blueviolet)
![Code Poetry](https://img.shields.io/badge/code-is_poetry-orange)
![Issues](https://img.shields.io/github/issues/Beskar-Libraries/Beskar.Pipelines)
![Repo Size](https://img.shields.io/github/repo-size/Beskar-Libraries/Beskar.Pipelines.svg)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](https://raw.githubusercontent.com/Beskar-Libraries/Beskar.Pipelines/main/LICENSE.md)

## About

- Built for **.NET 11**, NativeAOT-ready, and reflection-free on the hot path.
- **Fast**: `41 ns` / **24.4M req/s** (`0 B`) raw singleton pipelines, `149 ns` / **6.7M req/s** (`0 B`) compiled struct pipelines (zero delegate/closure allocations), `168 ns` (`0 B`) pooled ASP.NET Core end-to-end, `171 ns` (`0 B`) feature-gated pipelines, and zero-allocation local revocation lookups.
- **Compile-time wired**: `Beskar.Pipelines.Generator` emits closed struct-continuation executors, closed-generic NativeAOT-safe DI registrations, and declarative ASP.NET Core endpoints; requests pay zero cost for stages they do not opt into.
- **Transport-agnostic**: Run the exact same auth, localization, validation, rate-limit, idempotency, and `PipeReader`/`PipeWriter` handlers over Kestrel HTTP, raw HTTP, WebSockets, or in-memory transports.
- **Cluster-ready**: Plug in optional first-party adapters for canonically signed MQTT v5.0 distributed events and retained token revocations (`Beskar.Mqtt`), SHA-256 hash-chained compliance logs (`Beskar.Audit`), and instant kill-switch feature gates (`Beskar.FeatureFlags`).

---

## NuGet Packages Overview

| Package / Project | Description | NuGet Link |
| :--- | :--- | :--- |
| **Beskar.Pipelines** | Core dispatch engine, pooled contexts, HMAC-SHA256 auth, localization, rate limiter, concurrency bulkhead, response cache, idempotency, timeout/retry stages, raw HTTP/WebSocket/memory transports, and bundled Roslyn source generator. | [![NuGet Version](https://img.shields.io/nuget/v/Beskar.Pipelines.svg)](https://www.nuget.org/packages/Beskar.Pipelines/) |
| **Beskar.Pipelines.Contracts** | Lightweight zero-reflection contracts: `ICommand<T>`, `IQuery<T>`, `IStreamQuery<T>`, `IEvent`, `PipelineResult<T>`, `PipelineContext`, transport capability interfaces, and declarative attributes. | [![NuGet Version](https://img.shields.io/nuget/v/Beskar.Pipelines.Contracts.svg)](https://www.nuget.org/packages/Beskar.Pipelines.Contracts/) |
| **Beskar.Pipelines.AspNetCore** | Zero-reflection HTTP edge adapter: pooled `AspNetTransportContext`, declarative `[HttpEndpoint]` binding, raw Kestrel `PipeReader`/`PipeWriter` streaming, and pooled Server-Sent Events. | [![NuGet Version](https://img.shields.io/nuget/v/Beskar.Pipelines.AspNetCore.svg)](https://www.nuget.org/packages/Beskar.Pipelines.AspNetCore/) |
| **Beskar.Pipelines.Mqtt** | MQTT v5.0 distributed `[DistributedEvent]` bridge/subscriber with replay defense, retained cluster token revocation sync (`ITokenRevocationStore`), key rotation, and fail-closed broker governance powered by `Beskar.Mqtt`. | [![NuGet Version](https://img.shields.io/nuget/v/Beskar.Pipelines.Mqtt.svg)](https://www.nuget.org/packages/Beskar.Pipelines.Mqtt/) |
| **Beskar.Pipelines.Audit** | Compile-time conditional `[Audited]` stages recording executed operations and authorization denials (actor, tenant, target, structured fields, outcome, duration) into `Beskar.Audit` SHA-256 hash chains. | [![NuGet Version](https://img.shields.io/nuget/v/Beskar.Pipelines.Audit.svg)](https://www.nuget.org/packages/Beskar.Pipelines.Audit/) |
| **Beskar.Pipelines.FeatureFlags** | Compile-time conditional `[FeatureGate]` stage evaluating `Beskar.FeatureFlags` rules, rollouts, dark launches, and kill switches immediately after authentication. | [![NuGet Version](https://img.shields.io/nuget/v/Beskar.Pipelines.FeatureFlags.svg)](https://www.nuget.org/packages/Beskar.Pipelines.FeatureFlags/) |

---

## Quick Start

### 1. Declare a Request, Handler & Optional `[HttpEndpoint]`

```csharp
using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;

[Authorize(Roles = ["member", "admin"])]
[FeatureGate("checkout.v2")]
[RateLimit("orders", 20, 60)]
[Idempotent(300, RequireKey = true)]
[Audited("orders.create", Category = "Orders")]
[HttpEndpoint("POST", "/api/orders", SuccessStatusCode = 201)]
public sealed record CreateOrderCommand(string Sku, int Quantity)
   : ICommand<PipelineResult<OrderReceipt>>, IValidatable
{
   public bool TryValidate(IPipelineLocalizer localizer, string language, out PipelineError error)
   {
      if (string.IsNullOrWhiteSpace(Sku) || Quantity <= 0)
      {
         error = PipelineError.Validation("validation.failed", localizer.GetString(language, "validation.failed"));
         return false;
      }

      error = default;
      return true;
   }
}

public sealed class CreateOrderHandler(IPipelineDispatcher dispatcher)
   : ICommandHandler<CreateOrderCommand, PipelineResult<OrderReceipt>>
{
   public async ValueTask<PipelineResult<OrderReceipt>> HandleAsync(
      CreateOrderCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var receipt = new OrderReceipt($"ORD-{Guid.NewGuid():N}"[..12], command.Sku, command.Quantity, context.UserId);
      await dispatcher.PublishAsync(new OrderCreatedEvent(receipt.OrderId, command.Sku), context, ct);
      return PipelineResult<OrderReceipt>.Ok(receipt);
   }
}
```

### 2. Wire Up the Pipeline & Optional Adapters

```csharp
// Register underlying services for any optional adapters you enable:
builder.Services.AddBeskarFeatureFlags();
builder.Services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder)
   .AddInMemorySink(); // or AddEfCoreScopedSink<AppDbContext>()

builder.Services
   .AddBeskarPipelines()
   .UseHmacAuthentication(auth =>
   {
      auth.SecretKey = signingKey; // at least 32 UTF-8 bytes (or use SecretKeyBytes)
      auth.CookieName = "beskar_sid";
   })
   .UseLocalization(lang => lang.SupportedLanguages = ["en", "de", "es"])
   .UseFeatureFlags(ff => ff.Environment = "prod")
   .UseBeskarAudit()
   .UseMqttCluster(mqttClient, AppJsonContext.Default, mqtt => mqtt.HmacSecret = clusterSecret) // >= 32 bytes
   .AddGeneratedPipelineHandlers();

await using var app = builder.Build();
app.MapGeneratedPipelineEndpoints(AppJsonContext.Default);

// When using MQTT revocation sync, start retained revocation hydration on startup (e.g. via IHostedService):
await app.Services.GetRequiredService<MqttTokenRevocationSync>().StartAsync();
```

### 3. Dispatch Transport-Agnostically Anywhere

```csharp
// IPipelineDispatcher is Scoped; resolve inside a DI scope when outside an HTTP request.
await using var scope = app.Services.CreateAsyncScope();
var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

var transport = new InMemoryTransportContext()
   .WithMetadata("Authorization", $"Bearer {token}")
   .WithMetadata("Accept-Language", "de-DE")
   .WithMetadata("Idempotency-Key", "order-001");

var result = await dispatcher.SendAsync(new CreateOrderCommand("BESKAR-INGOT", 2), transport);
```

---

## Roslyn Source Generator

`Beskar.Pipelines.Generator` targets `netstandard2.0` (self-contained, zero unpackaged runtime dependencies) and runs automatically when you reference `Beskar.Pipelines`.

For your assembly it generates:
- `<Assembly>PipelineDispatcherExtensions` - `public` strongly-typed `SendAsync` and `StreamAsync` extensions for public contracts (keeping internal contracts in an assembly-prefixed `internal` class to avoid `InternalsVisibleTo` collisions), closed struct-continuation executors, and compile-time `IPipelineEventInvoker<TEvent>` classes for zero-reflection cross-assembly `PublishAsync` / `PublishParallelAsync`.
- `Add<Module>PipelineHandlers()` / `Map<Module>PipelineEndpoints(...)` (derived from `<AssemblyName>` or overridden via `[assembly: PipelineModule("Orders")]`, plus internal `AddGeneratedPipelineHandlers()` / `MapGeneratedPipelineEndpoints(...)` aliases) - registers handlers (honoring `[PipelineHandler(ServiceLifetime.*)]` on commands, queries, streams, and events), closed-generic built-in stage registrations for NativeAOT, compiled executors, idempotent cross-assembly event invokers, custom `[PipelineStage]` types, and declarative ASP.NET Core routes.
- Automatic discovery of optional `AuditAuthorizationStage` (`290`), `FeatureGateStage` (`310`), and `AuditStage` (`480`) when their adapters are referenced.
- Compile-time diagnostics **`BP0001`-`BP0007`** catching duplicate handlers, invalid `[PipelineStage]` declarations, invalid handlers, missing response contracts, unsafe `[CacheResponse]` keys, unsupported `IStreamQuery<T>` pipeline controls, and invalid `[HttpEndpoint]` bindings.

---

## Stages & Adapters Overview

| Component | Order / Role | Hot-Path Overhead | Highlights |
| :--- | :---: | :--- | :--- |
| **`ExceptionHandlingStage`** | `10` | 0 B sync path | Shields exceptions into localized errors + shielded `IPipelineExceptionObserver` |
| **`MetricsStage`** | `20` | 0 B | OpenTelemetry `Meter("Beskar.Pipelines")` counters & latency histograms |
| **`CorrelationStage`** | `100` | 0 B when supplied | Validates printable ASCII `X-Correlation-Id` (rejects control/CRLF) or generates 16-char hex ID |
| **`LanguageResolutionStage`** | `200` | 0 B | Negotiates `X-Lang` override -> cookie -> `Accept-Language` -> default (`en`, `de`, `es` built in) |
| **`TimeoutStage`** | `220` | Conditional | `TimeProvider`-driven cancellation returning localized `Unavailable` (`pipeline.timeout`) |
| **`AuditAuthorizationStage`** *(adapter)* | `290` | Conditional | Records `401`/`403` authorization denials on `[Audited]` operations (`RecordAuthorizationFailures`) |
| **`AuthorizationStage`** | `300` | 0 B cached | Wait-free HMAC-SHA256 `v2` cookies/Bearer, CSRF checks, key rotation, roles/scopes, revocation |
| **`FeatureGateStage`** *(adapter)* | `310` | **0 B** fast path | `Beskar.FeatureFlags` gating, tenant rollouts, dark launches, kill switches |
| **`ValidationStage`** | `320` | 0 B | Allocation-free `IValidatable.TryValidate` short-circuit after auth and feature gating |
| **`ConcurrencyLimitStage`** | `350` | **0 B** | Non-blocking global per-bucket bulkheads (`Retry-After: 1`) |
| **`RateLimitStage`** | `400` | **0 B** | Fixed-window limits partitioned by `Principal.PartitionKey` or `RemoteAddress` with `Retry-After` |
| **`ResponseCacheStage`** | `420` | Conditional | Bounded response cache (`X-Cache`); defaults `VaryByPrincipal = true` on `[Authorize]` queries |
| **`IdempotencyStage`** | `450` | Conditional | Lease-token `Idempotency-Key` deduplication (`X-Idempotent-Replay`) & optional SHA-256 fingerprinting |
| **`AuditStage`** *(adapter)* | `480` | Conditional | `Beskar.Audit` SHA-256 hash-chained records (ambient scoped & singleton `IAuditRecorder` sinks) |
| **`RetryStage`** | `490` | Conditional | Innermost exponential backoff + bounded jitter on transient `Unavailable` handler failures |
| **`Beskar.Pipelines.AspNetCore`** | Edge adapter | **0 B** pooled | Declarative `[HttpEndpoint]`, pre-binding auth, Kestrel raw `Pipe`, pooled SSE |
| **`Beskar.Pipelines.Mqtt`** | Cluster adapter | 0 B lookup | Canonical v2 HMAC MQTT v5.0 events with replay defense, retained revocation sync, key rotation, governance |

---

## Examples

Runnable end-to-end samples live in [`Examples/`](https://github.com/Beskar-Libraries/Beskar.Pipelines/tree/main/Examples):

- [**Core**](https://github.com/Beskar-Libraries/Beskar.Pipelines/tree/main/Examples/Beskar.Pipelines.Example.Core): Zero ASP.NET Core; `[RawPipeline]`, HMAC login cookies, German/Spanish localization, `[CacheResponse]`, `[Idempotent]`, `[RateLimit]`, parallel local events, `PipeReader` upload, `IAsyncEnumerable` stream, and logout revocation.
- [**ASP.NET Core**](https://github.com/Beskar-Libraries/Beskar.Pipelines/tree/main/Examples/Beskar.Pipelines.Example.AspNetCore): Declarative `[HttpEndpoint]` Kestrel server (`--self-test` live walkthrough) covering cookie auth, query/header binding, custom `ServerTimingStage`, idempotent orders, Kestrel `PipeReader`/`PipeWriter` binary upload & download, SSE streaming, and logout.
- [**Full Stack Cluster**](https://github.com/Beskar-Libraries/Beskar.Pipelines/tree/main/Examples/Beskar.Pipelines.Example.FullStack): Single-binary multi-node cluster combining `Pipelines`, `FeatureFlags` (`[FeatureGate]` + tenant rule + kill switch), `Audit` (`[Audited]` + SHA-256 chain verification), and `Mqtt` v5.0 (signed event bridge, `MqttPipelineServerGovernance` blocking a rogue client, and retained late-joiner token revocation sync).
- [**Multi-Assembly Modular Monolith**](https://github.com/Beskar-Libraries/Beskar.Pipelines/tree/main/Examples/MultiAssembly): Four-project solution (`Shared.Contracts`, `Orders.Module`, `Billing.Module`, `Host`) demonstrating `AddOrdersModulePipelineHandlers()` + `AddBillingModulePipelineHandlers()` + `AddGeneratedPipelineHandlers()` in one `IServiceCollection`, encapsulated `internal` handlers, and automatic cross-assembly `IEvent` fan-out.

---

## Documentation

Detailed reference guides live in [`Documentation/`](https://github.com/Beskar-Libraries/Beskar.Pipelines/blob/main/Documentation/README.md):

- **Core Guides**
  - [Pipeline Model & Source Generator](https://github.com/Beskar-Libraries/Beskar.Pipelines/blob/main/Documentation/Core/Pipeline-Model-And-Source-Generator.md)
  - [Built-In Stages](https://github.com/Beskar-Libraries/Beskar.Pipelines/blob/main/Documentation/Core/Built-In-Stages.md)
  - [Authentication & Security](https://github.com/Beskar-Libraries/Beskar.Pipelines/blob/main/Documentation/Core/Authentication-And-Security.md)
  - [Transports & Streaming](https://github.com/Beskar-Libraries/Beskar.Pipelines/blob/main/Documentation/Core/Transports-And-Streaming.md)
  - [Troubleshooting & NativeAOT](https://github.com/Beskar-Libraries/Beskar.Pipelines/blob/main/Documentation/Core/Troubleshooting-And-NativeAOT.md)
- **Adapter Guides**
  - [ASP.NET Core](https://github.com/Beskar-Libraries/Beskar.Pipelines/blob/main/Documentation/Adapters/AspNetCore.md)
  - [MQTT (`Beskar.Mqtt` v5.0)](https://github.com/Beskar-Libraries/Beskar.Pipelines/blob/main/Documentation/Adapters/Mqtt.md)
  - [Audit (`Beskar.Audit`)](https://github.com/Beskar-Libraries/Beskar.Pipelines/blob/main/Documentation/Adapters/Audit.md)
  - [Feature Flags (`Beskar.FeatureFlags`)](https://github.com/Beskar-Libraries/Beskar.Pipelines/blob/main/Documentation/Adapters/FeatureFlags.md)

---

## Performance Benchmarks

Engineered for struct-continuation dispatch, pooled contexts/transports, and zero heap allocations on hot paths.

> [!NOTE]
> **Reference Machine:**
> CPU: AMD Ryzen 9 9950X3D2 (16 cores / 32 threads),
> Memory: 64 GB DDR5,
> Runtime: `.NET 11.0.0` (`X64 RyuJIT x86-64-v4`)
>
> **Method:** BenchmarkDotNet `ShortRun` (`[MemoryDiagnoser]`), embedded `Beskar.Mqtt` v5.0 broker over `Memory` transport.
> **Reproduce:** Run `dotnet run -c Release --project Benchmarks/Beskar.Pipelines.Benchmarks` (includes populated revocation store hit/miss benchmarks and a matched delegate-chain baseline).

### Core Engine & Compiled Struct Pipeline

| Operation | Mean | Effective Rate | Allocated |
| :--- | ---: | :--- | ---: |
| **Raw Pipeline Singleton Query** (`[RawPipeline]`) | 41.02 ns | **24.4M req/s** | **0 B** |
| **Event Fan-Out** (2 local handlers) | 41.35 ns | **24.2M events/s** | **0 B** |
| **Fixed-Window Rate Limiter** (`TryAcquire`) | 36.91 ns | **27.1M ops/s** | **0 B** |
| **`Accept-Language` Negotiation** (weighted q-values) | 99.51 ns | **10.0M ops/s** | **0 B** |
| **HMAC-SHA256 Auth** (verified-token span cache) | 132.45 ns | **7.5M auths/s** | **0 B** |
| **Compiled Struct Pipeline** (public singleton query) | 149.0 ns | **6.7M req/s** | **0 B** |
| **Response Cache Hit** (`[CacheResponse]`) | 270.4 ns | **3.7M req/s** | 416 B |
| **8-Stage Protected Pipeline** (auth + validate + bulkhead + rate) | 457.45 ns | **2.2M req/s** | 40 B |
| **HMAC-SHA256 Auth** (uncached cold crypto) | 526.26 ns | **1.9M auths/s** | 520 B |
| **Idempotent Replay Hit** (`[Idempotent]`) | 530.6 ns | **1.9M req/s** | 120 B |

### Adapters (ASP.NET Core, FeatureFlags, Audit & MQTT v5.0)

| Adapter / Operation | Mean | Effective Rate | Allocated |
| :--- | ---: | :--- | ---: |
| **MQTT Token Revocation Local Lookup** (`IsRevoked`, empty-store fast path) | 1.18 ns | **850M lookups/s** | **0 B** |
| **Pooled ASP.NET Core End-to-End** (`RentPipelineTransport`) | 168.3 ns | **5.9M req/s** | **0 B** |
| **Feature Gate Pass-Through** (`[FeatureGate]`, fast path) | 171.6 ns | **5.8M req/s** | **0 B** |
| **Feature Gate Kill-Switch Block** (localized `503`) | 211.2 ns | **4.7M req/s** | **0 B** |
| **Audited Command + `Beskar.Audit` SHA-256 Hash Chain** | 1.42 µs | **706K cmds/s** | 1.30 KB |
| **MQTT End-to-End Signed Distributed Event** (sign + broker verify + wire + deserialize) | 17.15 µs | **58.3K events/s** | 8.34 KB |

---

## Key Aspects

- **Struct-Continuation Execution**: Each handler compiles to a sealed executor chaining stages via `struct` `IPipelineNext<TRequest, TResponse>` values; no `Func<Task>` delegate allocations and JIT devirtualization across every stage.
- **Zero-Cost Opt-In Stages**: Conditional stages (`[Authorize]`, `[FeatureGate]`, `[RateLimit]`, `[Idempotent]`, `[Audited]`, etc.) are statically omitted from executors that do not declare them.
- **Security First**: Constant-time `CryptographicOperations.FixedTimeEquals`, wait-free key-ring zeroing on dispose, fail-closed auth & broker governance, CSRF & CRLF protection, canonical MQTT v5.0 User Property signing + replay defense, and strictly bounded in-memory stores.
- **Native OpenTelemetry & Deterministic Testing**: `Meter("Beskar.Pipelines")` instrumentation and injected `TimeProvider` across auth expiry, rate windows, timeouts, retries, idempotency, caching, replay windows, and revocations.

---

## License

Beskar.Pipelines is free and open-source software licensed under the [MIT License](https://github.com/Beskar-Libraries/Beskar.Pipelines/blob/main/LICENSE.md).

Disclaimer: Beskar.Pipelines is an independent, free, open-source software project and is not affiliated with, endorsed by, or sponsored by The Walt Disney Company or Lucasfilm Ltd.
