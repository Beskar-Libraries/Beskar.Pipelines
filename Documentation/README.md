# Beskar.Pipelines Documentation

Concise reference guides for `Beskar.Pipelines` (`.NET 11`, NativeAOT-ready).

## Core
* [Pipeline Model & Source Generator](Core/Pipeline-Model-And-Source-Generator.md) — commands, queries, streams, events, struct-continuation dispatch, named/raw pipelines, custom stages, diagnostics `BP0001`–`BP0004`.
* [Built-In Stages](Core/Built-In-Stages.md) — stage execution order (10–480), validation, localization, timeouts, retries, bulkheads, rate limiting, response caching, idempotency, exception shielding, metrics.
* [Authentication & Security](Core/Authentication-And-Security.md) — HMAC-SHA256 session/bearer tokens, key rotation, verified-token cache, revocation, `[Authorize]` / `[AllowAnonymous]`, multi-tenant partitioning.
* [Transports & Streaming](Core/Transports-And-Streaming.md) — `ITransportContext`, capability interfaces (`ICookieTransport`, `IInputPipeTransport`, `IOutputPipeTransport`, `IStreamPushTransport`), `InMemoryTransportContext`, `WebSocketTransportContext`.

## Adapters
* [ASP.NET Core](Adapters/AspNetCore.md) — declarative `[HttpEndpoint]` codegen, on-demand binding, zero-copy Kestrel `PipeReader`/`PipeWriter`, SSE streaming, `AspNetTransportPool`, HTTP status mapping.
* [MQTT (`Beskar.Mqtt` v5.0)](Adapters/Mqtt.md) — distributed event bridge & subscriber, retained cluster token revocation sync, HMAC-SHA256 signing, broker governance.
* [Audit (`Beskar.Audit`)](Adapters/Audit.md) — `[Audited]` compliance stage, `IAuditableRequest`, singleton & scoped `IAuditRecorder` support, custom `MessageFormatter`, fail-closed semantics.
* [Feature Flags (`Beskar.FeatureFlags`)](Adapters/FeatureFlags.md) — `[FeatureGate]` gating, dark launches, kill switches, `IFeatureFlagContextContributor`, zero-allocation fast-fallthrough evaluation, `ToFlagContext()`.
