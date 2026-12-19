# Audit Adapter (`Beskar.Pipelines.Audit`)

`Beskar.Pipelines.Audit` provides a compile-time conditional stage (`AuditStage<TRequest, TResponse>`, order `480`) that records `[Audited]` pipeline executions into `Beskar.Audit` SHA-256 hash chains. Non-decorated requests incur zero overhead because `PipelineGenerator` omits `AuditStage` from their executors.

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

## Configuration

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
      o.FailClosed = true;
      o.MessageFormatter = e => $"[{e.Category}] {e.ActorId} -> {e.EventCode} ({e.TargetId}) = {e.Outcome}";
   })
   .AddGeneratedPipelineHandlers();
```

## Runtime Guarantees

* **Stage placement (order `290` and `480`)**: `AuditAuthorizationStage` (order `290`) records `Unauthorized` (`401`) and `Forbidden` (`403`) access denials on `[Audited]` operations when `RecordAuthorizationFailures = true` (default), and `UseBeskarAudit()` also registers an `IPipelineAuthorizationFailureObserver` so pre-binding HTTP `[PipelineEndpoint]` authorization rejections are recorded before body parsing. `AuditStage` (order `480`) runs after auth (`300`), feature gates (`310`), rate limits (`400`), cache (`420`), and idempotency (`450`) so cached or replayed requests do not duplicate compliance logs.
* **Singleton & Scoped `IAuditRecorder` safe**: `UseBeskarAudit()` resolves `IAuditRecorder` from the ambient `PipelineContext.RequestServices` scope when `UseAmbientRequestServices = true` (default) so scoped EF Core audit sinks participate atomically in the handler's transaction, falling back to `IServiceScopeFactory` when no ambient request scope is present. Pass a singleton directly via `UseBeskarAudit(recorder)` when zero DI lookup overhead is preferred.
* **Structured fields**: Automatically writes `request`, `outcome`, `durationMs`, `language`, `correlationId`, `tenantId`, optional `tokenId`/`remoteAddress`, `errorKind`/`errorCode` on failures, and `exceptionType` on exceptions, plus any fields written by `IAuditableRequest`.
* **Cancellation-resilient & fail-closed**: Records timed-out executions even if the request `CancellationToken` is already cancelled, and propagates audit sink failures by default (`FailClosed = true`).
* **Multi-assembly note**: Because stages are wired at compile time per assembly, any module assembly declaring `[Audited]` handlers must reference `Beskar.Pipelines.Audit` so the source generator wires `AuditAuthorizationStage` and `AuditStage` into its compiled executors.
