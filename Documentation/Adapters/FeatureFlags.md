# Feature Flags Adapter (`Beskar.Pipelines.FeatureFlags`)

`Beskar.Pipelines.FeatureFlags` wires `FeatureGateStage<TRequest, TResponse>` (order `310`) into requests decorated with `[FeatureGate("flag-key")]`, enabling percentage rollouts, tenant targeting, dark launches, and instant kill switches directly at the pipeline layer.

## Gating Requests

Apply one or more `[FeatureGate]` attributes (all gates must evaluate to `true`; multiple gates execute in deterministic `(Order, FlagKey)` order):

```csharp
[Authorize]
[FeatureGate("checkout.v2", Order = 1)]
[FeatureGate("payments.instant", Order = 2, ErrorKind = PipelineErrorKind.NotFound, DefaultValue = false)]
public sealed record CheckoutCommand(string CartId)
   : ICommand<PipelineResult<CheckoutReceipt>>, IFeatureFlagContextContributor
{
   public FlagContext EnrichFlagContext(FlagContext current, PipelineContext pipelineContext)
      => current.WithAttribute("cartId", CartId);
}
```

* `FeatureGateAttribute` supports `FlagKey`, `Order`, `DefaultValue` (fallback when the flag is not defined in the store, default `false`), `ErrorCode`, `ErrorKind` (`Unavailable` / `NotFound` / `Forbidden`), and `RetryAfterSeconds`.
* Declaring `[FeatureGate]` on an `IStreamQuery<T>` fails at compile time with **`BP0006`**.

## Setup

```csharp
services.AddBeskarFeatureFlags();

services
   .AddBeskarPipelines()
   .UseFeatureFlags(o =>
   {
      o.Environment = "prod";
      o.Region = "eu-central-1";
      o.AppVersionHeaderName = "X-App-Version"; // opt-in for non-security SemVer targeting
      o.DefaultRetryAfterSeconds = 30;
      o.WriteBlockedReasonHeader = false; // enable to emit X-Feature-Gate-Reason
   })
   .AddGeneratedPipelineHandlers();
```

Or pass an explicit `IFlagEvaluator` instance via `.UseFeatureFlags(evaluator, configure)`.

## `PipelineFeatureFlagOptions` Reference

| Property | Type | Default | Purpose |
| :--- | :--- | :--- | :--- |
| `Environment` | `string?` | `null` | Deployment environment populated on `FlagContext.Environment` (for example `"prod"`). |
| `Region` | `string?` | `null` | Cluster region populated on `FlagContext.Region` (for example `"eu-central-1"`). |
| `AppVersionHeaderName` | `string?` | `null` | Opt-in metadata/header name read into `FlagContext.AppVersion` (validated against SemVer-safe ASCII `[A-Za-z0-9.+-]`, max 64 chars). |
| `UseCorrelationIdAsAnonymousSessionId` | `bool` | `false` | Allows anonymous fallback to `PipelineContext.CorrelationId` as `FlagContext.SessionId` (disabled by default to prevent rollout brute-forcing). |
| `DefaultErrorCode` | `string` | `"feature.disabled"` | Default localized error code when a gate blocks execution. |
| `DefaultErrorKind` | `PipelineErrorKind` | `Unavailable` | Default error kind (`503` in HTTP) when a gate does not override `ErrorKind`. |
| `DefaultRetryAfterSeconds` | `int?` | `null` | Default `Retry-After` hint (seconds) when a gate omits `RetryAfterSeconds`. |
| `IncludeLanguageAttribute` | `bool` | `false` | Attaches negotiated `language` as a custom `FlagContext` attribute when `true`. |
| `WriteBlockedReasonHeader` | `bool` | `false` | Emits `FlagEvaluationReason` in `BlockedReasonHeaderName` when blocked. |
| `BlockedReasonHeaderName` | `string` | `"X-Feature-Gate-Reason"` | Response header name used when `WriteBlockedReasonHeader = true` (validated against RFC 9110 token chars). |
| `ContextEnricher` | `Func<PipelineContext, FlagContext, FlagContext>?` | `null` | Global enricher applied to projected `FlagContext` before evaluation. |
| `OnGateBlocked` | `Action<string, FlagEvaluation<bool>, PipelineContext>?` | `null` | Observer callback invoked whenever a gate blocks a request (exceptions are shielded). |

## Behavior & Hot-Path Performance

* **Executes at order `310` (immediately after `AuthorizationStage`)**: When `[Authorize]` is also applied (or `context.Principal` is pre-populated), `Principal.UserId`, `TenantId`, and `TokenId` are already available for deterministic rollouts and tenant targeting, while gated-off requests short-circuit before validation (`320`), bulkheads (`350`), rate limits (`400`), idempotency (`450`), auditing (`480`), and handlers.
* **Zero-allocation torn-snapshot-safe fast path (`171 ns / 0 B`)**: Inspects the lock-free `FlagSnapshot` first; when the flag is disabled, kill-switched, or has no targeting rules/rollouts/schedules, evaluates against `FlagContext.Empty` with zero heap allocation and re-evaluates with a full `FlagContext` if a concurrent live flag update activates targeting rules mid-call.
* **In-handler helper (`ToFlagContext`)**: Call `context.ToFlagContext(options)` inside any handler to reuse the exact same `FlagContext` projection with `IFlagEvaluator` or generated `[FlagSet]` classes. For anonymous requests with `UseCorrelationIdAsAnonymousSessionId = false` (default) and no targeting attributes configured, `ToFlagContext()` returns `FlagContext.Empty` with zero allocation even when `CorrelationStage` has set `CorrelationId`.
* **Client-header trust boundaries**: Never use client-supplied `AppVersionHeaderName` targeting rules as security-sensitive authorization gates.
* **Multi-assembly note**: Any module assembly declaring `[FeatureGate]` handlers must reference `Beskar.Pipelines.FeatureFlags` so the source generator wires `FeatureGateStage` into its compiled executors.
