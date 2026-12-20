# Audit Adapter (`Beskar.Pipelines.Audit`)

`Beskar.Pipelines.Audit` provides two compile-time conditional stages (`AuditAuthorizationStage`, order `290`, and `AuditStage`, order `480`) that record `[Audited]` pipeline executions and authorization denials into `Beskar.Audit` SHA-256 hash chains. Non-decorated requests incur zero overhead because `PipelineGenerator` omits both stages from their executors.

## Decorating Requests

```csharp
[Authorize(Roles = ["admin"])]
[Audited("orders.create", Category = "Orders", Severity = AuditSeverity.Notice)]
public sealed record CreateOrderCommand(string OrderRef, decimal Amount)
   : ICommand<PipelineResult<OrderReceipt>>, IAuditableRequest
{
   public string? AuditTargetId => OrderRef;

   public void WriteAuditFields(ref AuditExtraFieldsWriter fields)
      => fields.Add("amount", Amount);
}
```

When `EventCode` is omitted (`[Audited]`), it is derived once at startup in `pipeline.<snake_case>` form (stripping trailing `Command`/`Query`).

## Setup

```csharp
services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder)
   .AddInMemorySink(); // or AddEfCoreScopedSink<AppDbContext>()

services
   .AddBeskarPipelines()
   .UseBeskarAudit(o =>
   {
      o.DefaultCategory = "Pipelines";
      o.FailureSeverity = AuditSeverity.Warning;
      o.UnhandledExceptionSeverity = AuditSeverity.Critical;
      o.CancellationSeverity = AuditSeverity.Warning;
      o.FailClosed = true;
      o.MessageFormatter = e => $"[{e.Category}] {e.ActorId} -> {e.EventCode} ({e.TargetId}) = {e.Outcome}";
   })
   .AddGeneratedPipelineHandlers();
```

> [!IMPORTANT]
> **Compliance defaults & scope notes:**
> * `UseBeskarAudit()` registers a fail-fast startup guard (`AuditRecorderRegistrationGuard`) so forgetting `AddBeskarAudit(...)` fails immediately under `ValidateOnBuild = true` rather than after a handler executes.
> * `IncludeRemoteAddress` and `IncludeTokenId` default to **`true`**; disable them or configure `Beskar.Audit`'s `IAuditRedactor` if your compliance policy prohibits storing client IPs or token IDs in audit extra fields.
> * `AuditStage` runs at order `480` (after `[CacheResponse]` `420` and `[Idempotent]` `450`), so cache hits and idempotent replays do not duplicate audit records. `[Audited]` is not supported on `IStreamQuery<T>` and fails at compile time with **`BP0006`**.

## `PipelineAuditOptions` Reference

| Property | Type | Default | Purpose |
| :--- | :--- | :--- | :--- |
| `DefaultCategory` | `string` | `"Pipelines"` | Fallback audit category when `[Audited(Category = ...)]` is omitted. |
| `TenantScopeType` | `string` | `"tenant"` | Audit scope type used when `Principal.TenantId` is populated. |
| `FallbackScopeType` | `string` | `"pipeline"` | Audit scope type when no `TenantId` is present. |
| `DefaultScopeId` | `string` | `"global"` | Audit scope ID when no `TenantId` is present. |
| `AnonymousActorId` | `string` | `"anonymous"` | Actor ID recorded for unauthenticated callers. |
| `DefaultSeverity` | `AuditSeverity` | `Notice` | Severity for successful audited executions. |
| `FailureSeverity` | `AuditSeverity` | `Warning` | Severity for audited executions returning a failed `PipelineResult`. |
| `AuthorizationFailureSeverity` | `AuditSeverity` | `Warning` | Severity for `401`/`403` authorization denials recorded by `AuditAuthorizationStage` or HTTP pre-binding auth. |
| `UnhandledExceptionSeverity` | `AuditSeverity` | `Critical` | Severity for audited executions throwing an unhandled exception. |
| `CancellationSeverity` | `AuditSeverity?` | `null` | Optional severity override for caller `OperationCanceledException` (falls back to `UnhandledExceptionSeverity` when `null`). |
| `PostCancellationWriteTimeout` | `TimeSpan` | `5 seconds` | Bounded timeout used when flushing a compliance record after the request `CancellationToken` has already been canceled. |
| `RecordAuthorizationFailures` | `bool` | `true` | Enables `AuditAuthorizationStage` (`290`) and `IPipelineAuthorizationFailureObserver` for `401`/`403` denials. |
| `UseAmbientRequestServices` | `bool` | `true` | Resolves `IAuditRecorder` from `PipelineContext.RequestServices` so scoped sinks share the handler's transaction (falls back to `IServiceScopeFactory`). |
| `IncludeTokenId` | `bool` | `true` | Includes authenticated `Principal.TokenId` in structured extra fields. |
| `IncludeRemoteAddress` | `bool` | `true` | Includes transport `RemoteAddress` in structured extra fields. |
| `FailClosed` | `bool` | `true` | Propagates audit sink failures to prevent silent compliance loss; when `false`, forwards errors to `OnAuditError`. |
| `MessageFormatter` | `Func<PipelineAuditEventContext, string?>?` | `null` | Optional custom message formatter; returning `null` falls back to the default message. |
| `OnAuditError` | `Action<PipelineAuditEventContext, Exception>?` | `null` | Callback invoked when audit recording throws while `FailClosed = false` (exceptions thrown by the callback are shielded). |

## Runtime Guarantees

* **Stage placement (order `290` and `480`)**: `AuditAuthorizationStage` (order `290`) records `Unauthorized` (`401`) and `Forbidden` (`403`) access denials on `[Audited]` operations when `RecordAuthorizationFailures = true`, and `UseBeskarAudit()` registers an `IPipelineAuthorizationFailureObserver` so pre-binding HTTP `[HttpEndpoint]` authorization rejections are recorded before body parsing without duplicating handler-returned `Forbidden` errors. `AuditStage` (order `480`) runs after auth (`300`), feature gates (`310`), validation (`320`), bulkheads (`350`), rate limits (`400`), cache (`420`), and idempotency (`450`).
* **First-class ambient correlation & client IP**: Populates `AuditAmbientContext` with `CorrelationId` and `ClientIp` (in addition to structured fields `request`, `outcome`, `durationMs`, `language`, `correlationId`, `tenantId`, optional `tokenId`/`remoteAddress`, `errorKind`/`errorCode`, and `exceptionType`) so `Beskar.Audit` correlation and anomaly queries work natively.
* **Isolated audit error handling**: Audit recording runs outside the handler `try/catch` so a sink failure after a succeeded handler never records a false `Critical` exception entry. If both the handler and the audit sink throw under `FailClosed = true`, both exceptions are preserved in an `AggregateException`.
* **Singleton & scoped `IAuditRecorder` support**: Pass a singleton directly via `UseBeskarAudit(recorder)` when zero DI lookup overhead is preferred, or rely on `UseAmbientRequestServices = true` for transactional EF Core audit sinks.
* **Multi-assembly note**: Any module assembly declaring `[Audited]` handlers must reference `Beskar.Pipelines.Audit` so the source generator wires `AuditAuthorizationStage` and `AuditStage` into its compiled executors.
