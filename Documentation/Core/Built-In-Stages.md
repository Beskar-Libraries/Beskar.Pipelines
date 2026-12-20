# Built-In Stages

Stages execute in ascending `Order`. Conditional stages are omitted completely from compiled executors unless the request opts in.

## Execution Flow

```mermaid
flowchart TD
   S10["10 ExceptionHandlingStage (fault boundary)"] --> S20["20 MetricsStage (OpenTelemetry + counters)"]
   S20 --> S100["100 CorrelationStage (X-Correlation-Id)"]
   S100 --> S200["200 LanguageResolutionStage (X-Lang -> cookie -> Accept-Language)"]
   S200 --> S220["220 TimeoutStage ([PipelineTimeout])"]
   S220 --> S290["290 AuditAuthorizationStage ([Audited] 401/403)"]
   S290 --> S300["300 AuthorizationStage ([Authorize])"]
   S300 --> S310["310 FeatureGateStage ([FeatureGate])"]
   S310 --> S320["320 ValidationStage (IValidatable)"]
   S320 --> S350["350 ConcurrencyLimitStage ([ConcurrencyLimit])"]
   S350 --> S400["400 RateLimitStage ([RateLimit])"]
   S400 --> S420["420 ResponseCacheStage ([CacheResponse])"]
   S420 --> S450["450 IdempotencyStage ([Idempotent])"]
   S450 --> S480["480 AuditStage ([Audited])"]
   S480 --> S490["490 RetryStage ([PipelineRetry])"]
   S490 --> H["Handler (ICommandHandler / IQueryHandler)"]
```

## Stage Execution Order

| Order | Stage | Opt-In Trigger | Purpose |
| ---: | :--- | :--- | :--- |
| `10` | `ExceptionHandlingStage` | `IPipelineFailureFactory<T>` | Shields unhandled exceptions into localized `Unexpected` errors and notifies `IPipelineExceptionObserver` (observer throws are shielded). |
| `20` | `MetricsStage` | Global (`EnableMetrics`) | Records request count, latency, and stage counters via `Meter("Beskar.Pipelines")` (including synchronous throws). |
| `100` | `CorrelationStage` | Global | Validates `X-Correlation-Id` (trims ASCII spaces only; requires printable non-space ASCII `0x21`-`0x7E`, max 128 chars). Rejects invalid/CRLF values and generates a fresh 16-char hex ID, echoing it on the response. |
| `200` | `LanguageResolutionStage` | Global | Negotiates BCP-47 language in priority order: `OverrideMetadataKey` (`X-Lang`) -> cookie (`beskar_lang`) -> `Accept-Language` -> `DefaultLanguage` (`en`, `de`, `es` built in). |
| `220` | `TimeoutStage` | `[PipelineTimeout(ms)]` | Cancels linked `CancellationToken` via `TimeProvider` and returns localized `Unavailable` (`pipeline.timeout`). |
| `290` | `AuditAuthorizationStage` *(adapter)* | `[Audited]` | Records `Unauthorized`/`Forbidden` denials on audited requests (`RecordAuthorizationFailures = true`). |
| `300` | `AuthorizationStage` | `[Authorize]` (`HonorAllowAnonymous`) | Authenticates cookie/Bearer token, checks cookie CSRF rules, verifies roles/scopes, populates `context.Principal`. |
| `310` | `FeatureGateStage` *(adapter)* | `[FeatureGate("key")]` | Evaluates `Beskar.FeatureFlags` with populated principal before validation or quota stages. |
| `320` | `ValidationStage` | `IValidatable` | Allocation-free `TryValidate(localizer, language, out error)` short-circuit after authentication and feature gating. |
| `350` | `ConcurrencyLimitStage` | `[ConcurrencyLimit("bucket", max)]` | Non-blocking **global per-bucket** bulkhead limiting in-flight concurrency (`Retry-After: 1`). |
| `400` | `RateLimitStage` | `[RateLimit("bucket", permits, sec)]` | Fixed-window limiter partitioned by `Principal.PartitionKey` (`PartitionByPrincipal = true`) or `RemoteAddress`, sets `X-RateLimit-*` / `Retry-After`; preserves active exhausted buckets under key floods and fails closed when all tracked keys are exhausted. |
| `420` | `ResponseCacheStage` | `[CacheResponse(ttlSec)]` | Bounded response cache varying by language and principal (`X-Cache: HIT` / `MISS`); never caches failed results. |
| `450` | `IdempotencyStage` | `[Idempotent(ttlSec)]` | Deduplicates retries by `Idempotency-Key` (`X-Idempotent-Replay: true`) with lease-token ownership protection and optional SHA-256 payload fingerprinting (`ICacheKeyable` or `ValidatePayload = true`); abandons on transient failures (`Unavailable`, `Unexpected`, `RateLimited`). |
| `480` | `AuditStage` *(adapter)* | `[Audited]` | Records executed requests, outcomes, and duration into `Beskar.Audit` SHA-256 hash chains. |
| `490` | `RetryStage` | `[PipelineRetry(max, delayMs)]` | Innermost exponential backoff retry with bounded additive jitter (`MaxJitterMilliseconds`, default 25%) on transient `Unavailable` handler failures; never retries auth, validation, feature-gate, bulkhead, or rate-limit rejections, and honors `context.SuppressRetry`. |

## Response Caching & `ICacheKeyable`

> [!IMPORTANT]
> **`[CacheResponse]` isolation:** When `[CacheResponse]` is combined with `[Authorize]` (without `[AllowAnonymous]`), the source generator defaults `VaryByPrincipal = true` automatically to prevent cross-user response leakage; on anonymous queries it defaults to `false`. Stateful non-record classes decorated with `[CacheResponse]` trigger compile-time error **`BP0005`** unless they implement `ICacheKeyable` or override `ToString()`.

Implement `ICacheKeyable` on non-record classes, queries with collection properties, or requests where you want an explicit, allocation-conscious cache key (or idempotency payload fingerprint):

```csharp
[Authorize]
[CacheResponse(60, VaryByLanguage = true)]
public sealed class SearchCatalogQuery(string term, int page)
   : IQuery<PipelineResult<CatalogPage>>, ICacheKeyable
{
   public string Term { get; } = term;

   public int Page { get; } = page;

   public string GetCacheKey()
      => string.Create(CultureInfo.InvariantCulture, $"{Term}:{Page}");
}
```

## Results, Unit & Context Items

* **`PipelineResult<T>`**: `readonly record struct` representing success (`PipelineResult<T>.Ok(value)` or implicit conversion from `T`) or structured failure (`PipelineResult<T>.Fail(error)` or implicit conversion from `PipelineError`). Inspect safely via `IsSuccess`, `IsFailure`, `TryGetValue(out var value)`, `TryGetError(out var error)`, `ToString()`, or `ToMemoryResult()` (converting to `Beskar.Memory.Result<T, PipelineError>`).
* **`PipelineUnit`**: Zero-size value type for commands with no response payload (`ICommand<PipelineResult<PipelineUnit>>`, returning `PipelineUnit.Ok`; maps to HTTP `204 No Content` by default in ASP.NET Core).
* **`PipelineContext` items**: Share per-request typed values between custom stages and handlers via `context.SetItem(key, value)`, `context.TryGetItem<T>(key, out var value)`, and `context.RemoveItem(key)`. Pooled contexts clear all items automatically on return.

## Localization (`LanguageOptions` & `DictionaryPipelineLocalizer`)

Configure language negotiation via `UseLocalization(...)`:

| `LanguageOptions` Property | Default | Purpose |
| :--- | :--- | :--- |
| `SupportedLanguages` | `["en", "de", "es"]` | Ordered list of supported BCP-47 language tags. |
| `DefaultLanguage` | `"en"` | Fallback language when no supported preference matches. |
| `OverrideMetadataKey` | `"X-Lang"` | Highest-priority single-request override header/metadata. |
| `CookieName` | `"beskar_lang"` | Cookie checked via `ICookieTransport` when override is absent. |
| `AcceptLanguageHeaderName` | `"Accept-Language"` | RFC 9110 weighted `Accept-Language` header (supports multi-subtag fallback such as `zh-Hans-CN` -> `zh-Hans` -> `zh`). |
| `ResponseHeaderName` | `"Content-Language"` | Response metadata/header populated with the resolved language. |

`DictionaryPipelineLocalizer` ships with 15 built-in keys across `en`, `de`, and `es` (`auth.unauthorized`, `auth.invalid_token`, `auth.forbidden`, `auth.csrf_rejected`, `ratelimit.exceeded`, `validation.failed`, `not_found`, `unexpected`, `pipeline.timeout`, `idempotency.key_required`, `idempotency.invalid_key`, `idempotency.in_progress`, `idempotency.payload_mismatch`, `pipeline.concurrency_exceeded`, `feature.disabled`). Override or add keys via `customTranslations`:

```csharp
var translations = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
{
   ["en"] = new Dictionary<string, string>(StringComparer.Ordinal)
   {
      ["orders.out_of_stock"] = "Requested item is out of stock."
   },
   ["de"] = new Dictionary<string, string>(StringComparer.Ordinal)
   {
      ["orders.out_of_stock"] = "Der angeforderte Artikel ist nicht auf Lager."
   }
};

builder.Services
   .AddBeskarPipelines()
   .UseLocalization(lang => lang.SupportedLanguages = ["en", "de", "es"], translations);
```

## OpenTelemetry & `PipelineMetrics`

When `PipelineOptions.EnableMetrics` is `true` (default), `PipelineMetrics` registers an OpenTelemetry `Meter(PipelineMetrics.MeterName)` (`"Beskar.Pipelines"`) emitting 11 instruments and an atomic lock-free `CaptureSnapshot()` returning `PipelineMetricsSnapshot`:

| Instrument Name | Type | Unit | Snapshot Property |
| :--- | :--- | :--- | :--- |
| `beskar.pipelines.requests` | `Counter<long>` | `{request}` | `TotalRequests` |
| `beskar.pipelines.duration` | `Histogram<double>` | `ms` | - |
| `beskar.pipelines.auth_failures` | `Counter<long>` | `{failure}` | `AuthFailures` |
| `beskar.pipelines.rate_limit_hits` | `Counter<long>` | `{hit}` | `RateLimitHits` |
| `beskar.pipelines.validation_failures` | `Counter<long>` | `{failure}` | `ValidationFailures` |
| `beskar.pipelines.timeouts` | `Counter<long>` | `{timeout}` | `Timeouts` |
| `beskar.pipelines.unhandled_exceptions` | `Counter<long>` | `{exception}` | `UnhandledExceptions` |
| `beskar.pipelines.idempotent_replays` | `Counter<long>` | `{replay}` | `IdempotentReplays` |
| `beskar.pipelines.retries` | `Counter<long>` | `{retry}` | `Retries` |
| `beskar.pipelines.concurrency_rejections` | `Counter<long>` | `{rejection}` | `ConcurrencyRejections` |
| `beskar.pipelines.cache_hits` | `Counter<long>` | `{hit}` | `CacheHits` |

```csharp
builder.Services
   .AddOpenTelemetry()
   .WithMetrics(metrics => metrics.AddMeter(PipelineMetrics.MeterName));
```

## Bounded Memory & DI Replacement

Every built-in in-memory store (`FixedWindowRateLimiter`, `InMemoryIdempotencyStore`, `InMemoryResponseCache`, `InMemoryTokenRevocationStore`, `PipelineContextPool`) enforces strict upper bounds configured via `PipelineOptions`:

| `PipelineOptions` Property | Default | Controls |
| :--- | ---: | :--- |
| `MaxPooledContexts` | `1024` | Maximum pooled `PipelineContext` instances. |
| `MaxResponseCacheEntries` | `20_000` | Maximum entries in `InMemoryResponseCache`. |
| `MaxIdempotencyEntries` | `50_000` | Maximum entries in `InMemoryIdempotencyStore`. |
| `MaxRateLimitKeys` | `100_000` | Maximum tracked keys in `FixedWindowRateLimiter`. |
| `MaxRevokedTokens` | `100_000` | Maximum active revoked token IDs in `InMemoryTokenRevocationStore`. |
| `EnableMetrics` | `true` | Registers `PipelineMetrics` and OpenTelemetry instrumentation. |

Swap any backing primitive via `UseRateLimiter`, `UseIdempotencyStore`, `UseConcurrencyLimiter`, `UseResponseCache`, `UseTokenRevocationStore`, `UseLocalizer`, `UseExceptionObserver`, `UseExternalEventBridge`, or `UseTimeProvider`.
