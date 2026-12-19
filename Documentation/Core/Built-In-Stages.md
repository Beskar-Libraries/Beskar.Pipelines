# Built-In Stages

Stages execute in ascending `Order`. Conditional stages are omitted completely from compiled executors unless the request opts in.

## Stage Execution Order

| Order | Stage | Opt-In Trigger | Purpose |
| ---: | :--- | :--- | :--- |
| `10` | `ExceptionHandlingStage` | `IPipelineFailureFactory<T>` | Shields unhandled exceptions into localized `Unexpected` errors and notifies `IPipelineExceptionObserver`. |
| `20` | `MetricsStage` | Global (`EnableMetrics`) | Records request count, latency, and stage counters via `Meter("Beskar.Pipelines")`. |
| `100` | `CorrelationStage` | Global | Reads/sanitizes `X-Correlation-Id` (CRLF-stripped) or generates a 16-char hex ID and echoes it on the response. |
| `200` | `LanguageResolutionStage` | Global | Negotiates BCP-47 language from cookie -> `Accept-Language` -> default language (`en`, `de`, `es` built in). |
| `220` | `TimeoutStage` | `[PipelineTimeout(ms)]` | Cancels linked `CancellationToken` via `TimeProvider` and returns localized `Unavailable` (`pipeline.timeout`). |
| `240` | `RetryStage` | `[PipelineRetry(max, delayMs)]` | Exponential backoff retry with bounded additive jitter (`MaxJitterMilliseconds`, default 25%) on transient `Unavailable` errors using `TimeProvider`; skips bulkhead (`ConcurrencyLimitStage`), feature-gate (`FeatureGateStage`), and `context.SuppressRetry` rejections. |
| `290` | `AuditAuthorizationStage` *(adapter)* | `[Audited]` | Records `Unauthorized`/`Forbidden` access denials on audited requests (`RecordAuthorizationFailures = true`). |
| `300` | `AuthorizationStage` | `[Authorize]` (`HonorAllowAnonymous`) | Authenticates cookie/Bearer token, checks roles/scopes, populates `context.Principal`. |
| `310` | `FeatureGateStage` *(adapter)* | `[FeatureGate("key")]` | Evaluates `Beskar.FeatureFlags` with populated principal before consuming quotas. |
| `320` | `ValidationStage` | `IValidatable` | Allocation-free `TryValidate(localizer, language, out error)` short-circuit after auth and feature gating. |
| `350` | `ConcurrencyLimitStage` | `[ConcurrencyLimit("bucket", max)]` | Non-blocking bulkhead limiting in-flight concurrency (`Retry-After: 1`). |
| `400` | `RateLimitStage` | `[RateLimit("bucket", permits, sec)]` | Fixed-window limiter partitioned by `Principal.PartitionKey` or `RemoteAddress`, sets `X-RateLimit-*` / `Retry-After`; never evicts active exhausted buckets under key floods (fails closed when all tracked keys are exhausted). |
| `420` | `ResponseCacheStage` | `[CacheResponse(ttlSec)]` | Bounded response cache varying by language/principal (`X-Cache: HIT` / `MISS`); defaults `VaryByPrincipal = true` on `[Authorize]` queries. |
| `450` | `IdempotencyStage` | `[Idempotent(ttlSec)]` | Deduplicates retries by `Idempotency-Key` (`X-Idempotent-Replay: true`) with lease-token ownership protection and optional SHA-256 payload fingerprinting (`ICacheKeyable` or `ValidatePayload = true`); abandons on transient failures. |
| `480` | `AuditStage` *(adapter)* | `[Audited]` | Records executed requests, outcomes, and duration into `Beskar.Audit`. |

## Bounded Memory & DI Replacement

Every built-in in-memory store (`FixedWindowRateLimiter`, `InMemoryIdempotencyStore`, `InMemoryResponseCache`, `InMemoryTokenRevocationStore`, `PipelineContextPool`) enforces strict upper bounds configured via `PipelineOptions`:

```csharp
services
   .AddBeskarPipelines(o =>
   {
      o.MaxPooledContexts = 512;
      o.MaxRateLimitKeys = 50_000;
      o.MaxRevokedTokens = 50_000;
      o.MaxIdempotencyEntries = 20_000;
      o.MaxResponseCacheEntries = 10_000;
   })
   .UseLocalization(lang =>
   {
      lang.DefaultLanguage = "en";
      lang.SupportedLanguages = ["en", "de", "es"];
   })
   .AddGeneratedPipelineHandlers();
```

Swap any backing primitive via `UseRateLimiter`, `UseIdempotencyStore`, `UseConcurrencyLimiter`, `UseResponseCache`, `UseLocalizer`, `UseExceptionObserver`, or `UseTimeProvider`.
