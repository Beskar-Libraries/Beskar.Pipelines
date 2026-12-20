# Beskar.Pipelines Documentation

Reference guides for `Beskar.Pipelines` (`.NET 11`, NativeAOT-ready).

## Core
* [Pipeline Model & Source Generator](Core/Pipeline-Model-And-Source-Generator.md) - commands, queries, streams, events, struct-continuation dispatch, named/raw pipelines, custom stages, multi-assembly composition, and diagnostics `BP0001`-`BP0007`.
* [Built-In Stages](Core/Built-In-Stages.md) - stage execution order (`10`-`490`), Mermaid execution flow, validation, localization (`LanguageOptions` & `DictionaryPipelineLocalizer`), timeouts, retries, bulkheads, rate limiting, response caching (`ICacheKeyable`), idempotency, exception shielding, `PipelineMetrics` / OpenTelemetry, and `PipelineResult<T>`.
* [Authentication & Security](Core/Authentication-And-Security.md) - HMAC-SHA256 `v2` session/bearer tokens, key rotation, CSRF protection, verified-token cache, revocation, `PipelineSessionExtensions`, `[Authorize]` / `[AllowAnonymous]`, `HmacAuthOptions` reference, and production security checklist.
* [Transports & Streaming](Core/Transports-And-Streaming.md) - `ITransportContext`, capability interfaces (`ICookieTransport`, `IInputPipeTransport`, `IOutputPipeTransport`, `IStreamPushTransport`, `IFormTransport`, `IHttpRequestMetadata`), `RawHttpTransportContext`, `RawHttpCookieFormatter`, `CookieSpec`, `WebSocketTransportContext`, and `InMemoryTransportContext`.
* [Troubleshooting & NativeAOT](Core/Troubleshooting-And-NativeAOT.md) - compiler diagnostics (`BP0001`-`BP0007`), NativeAOT `JsonSerializerContext` requirements, multi-assembly / `InternalsVisibleTo` composition, and deterministic testing with `TimeProvider`.

## Adapters
* [ASP.NET Core](Adapters/AspNetCore.md) - declarative `[HttpEndpoint]` codegen, pre-binding auth, on-demand binding (`ISpanParsable<T>` & scalar types), `HttpBodyMode`/`HttpResponseMode`, Kestrel `PipeReader`/`PipeWriter`, SSE streaming, `PipelineErrorResponse`, and manual endpoint helpers.
* [MQTT (`Beskar.Mqtt` v5.0)](Adapters/Mqtt.md) - distributed event bridge & subscriber, canonical v2 HMAC signing over User Properties, replay protection (`pipeline.ts`/`pipeline.nonce`), retained cluster token revocation sync, key rotation, fail-closed broker governance, and `MqttPipelineOptions` reference.
* [Audit (`Beskar.Audit`)](Adapters/Audit.md) - `[Audited]` compliance stages (`AuditAuthorizationStage` 290 & `AuditStage` 480), `IAuditableRequest`, ambient scoped & singleton `IAuditRecorder` support, `PipelineAuditOptions` reference, and fail-closed semantics.
* [Feature Flags (`Beskar.FeatureFlags`)](Adapters/FeatureFlags.md) - `[FeatureGate]` gating, dark launches, kill switches, `IFeatureFlagContextContributor`, zero-allocation fast-fallthrough evaluation, `ToFlagContext()`, and `PipelineFeatureFlagOptions` reference.
