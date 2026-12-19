# Feature Flags Adapter (`Beskar.Pipelines.FeatureFlags`)

`Beskar.Pipelines.FeatureFlags` wires `FeatureGateStage<TRequest, TResponse>` (order `310`) into requests decorated with `[FeatureGate("flag-key")]`, enabling percentage rollouts, tenant targeting, dark launches, and instant kill switches directly at the pipeline layer.

## Gating Requests

Apply one or more `[FeatureGate]` attributes (all gates must evaluate to `true`):

```csharp
[Authorize]
[FeatureGate("checkout.v2")]
[FeatureGate("payments.instant", ErrorKind = PipelineErrorKind.NotFound)] // dark-launch as HTTP 404
public sealed record CheckoutCommand(string CartId)
   : ICommand<PipelineResult<CheckoutReceipt>>, IFeatureFlagContextContributor
{
   public FlagContext EnrichFlagContext(FlagContext current, PipelineContext pipelineContext)
      => current.WithAttribute("cartId", CartId);
}
```

## Setup

```csharp
services.AddBeskarFeatureFlags();

services
   .AddBeskarPipelines()
   .UseFeatureFlags(o =>
   {
      o.Environment = "prod";
      o.Region = "eu-central-1";
      o.AppVersionHeaderName = "X-App-Version";
      o.WriteBlockedReasonHeader = false; // enable to emit X-Feature-Gate-Reason
   })
   .AddGeneratedPipelineHandlers();
```

## Behavior & Hot-Path Performance

* **Executes at order `310` (immediately after `AuthorizationStage`)**: `Principal.UserId`, `TenantId`, and `TokenId` are already populated for deterministic rollouts and tenant targeting, while gated-off requests short-circuit before concurrency limits, rate limits, idempotency, auditing, and handlers.
* **Zero-allocation fast path (`171 ns / 0 B`)**: Inspects the lock-free `FlagSnapshot` first; when the flag is disabled, kill-switched, or a fast-fallthrough flag with no targeting rules/rollouts/schedules, evaluates with `FlagContext.Empty` and zero heap allocation.
* **Localized errors**: Returns localized `"feature.disabled"` messages (`en`/`de`/`es` built in) with configurable `ErrorCode`, `ErrorKind` (`Unavailable` / `NotFound` / `Forbidden`), and optional `RetryAfterSeconds`.
* **In-handler helper**: Call `context.ToFlagContext(options)` inside any handler to reuse the exact same `FlagContext` projection with `IFlagEvaluator` or generated `[FlagSet]` classes.
* **Client-header trust boundaries**: `SessionId` is populated only from authenticated `Principal.TokenId` by default (`UseCorrelationIdAsAnonymousSessionId = false`) so anonymous callers cannot vary `X-Correlation-Id` to game percentage rollouts. `AppVersionHeaderName` defaults to `null` (opt-in) and validates values against SemVer-safe ASCII characters (`[A-Za-z0-9.+-]`, max 64 chars); never use client-supplied header targeting rules as security-sensitive authorization gates.
