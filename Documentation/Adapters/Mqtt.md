# MQTT Adapter (`Beskar.Pipelines.Mqtt`)

`Beskar.Pipelines.Mqtt` bridges `[DistributedEvent]` messages across services and synchronizes session revocations cluster-wide over `Beskar.Mqtt` v5.0 with canonical HMAC-SHA256 signing, replay protection, zero-downtime key rotation, and fail-closed broker governance.

## Topic Layout & MQTT v5.0 Headers

| Topic | Retain | Purpose |
| :--- | :---: | :--- |
| `{prefix}/events/{topic}` | `false` | Forwards `[DistributedEvent("{topic}")]` payloads serialized via `IMqttEventSerializer` (`JsonContextMqttEventSerializer` for NativeAOT). |
| `{prefix}/revocations/{tokenId}` | `true` *(configurable)* | Broadcasts `{"tid":"...","exp":unix}` revocations with MQTT v5.0 `MessageExpiryInterval` so peers reject compromised tokens immediately and late-joining nodes auto-hydrate active revocations. |

MQTT v5.0 User Properties carry `pipeline.node`, `pipeline.retain` (`"1"` or `"0"`), `pipeline.ttl` (seconds on revocations), `pipeline.event_type`, `pipeline.ts` (UTC Unix seconds on events), `pipeline.nonce` (128-bit hex nonce on events), optional `pipeline.correlation_id`, `pipeline.tenant_id`, `pipeline.user_id`, `pipeline.language`, and optional `x-beskar-signature`.

## Setup

```csharp
[DistributedEvent("orders/created")]
public sealed record OrderCreatedEvent(string OrderId, decimal Amount) : IEvent;

services
   .AddBeskarPipelines()
   .UseHmacAuthentication(auth => auth.SecretKeyBytes = sessionKeyBytes)
   .UseMqttCluster(mqttClient, AppJsonContext.Default, mqtt =>
   {
      mqtt.TopicPrefix = "beskar/pipelines";
      mqtt.NodeId = Environment.MachineName; // safe across restarts: retained revocations always re-hydrate
      mqtt.HmacSecretBytes = clusterSecretBytes; // >= 32 bytes (or HmacSecret)
      mqtt.PreviousHmacSecretBytes = [previousClusterSecretBytes]; // zero-downtime key rotation
   })
   .AddGeneratedPipelineHandlers();

// Start retained revocation hydration on startup (for example in an IHostedService):
var revocations = provider.GetRequiredService<MqttTokenRevocationSync>();
await revocations.StartAsync();

// Subscribe to remote distributed events (typed or raw payloads):
var subscriber = provider.GetRequiredService<MqttEventSubscriber>();
await using var typedSub = await subscriber.SubscribeAsync<OrderCreatedEvent>(
   "orders/#",
   (envelope, evt, ct) => HandleRemoteOrderAsync(envelope, evt, ct));

await using var rawSub = await subscriber.SubscribeRawAsync(
   "orders/created",
   (envelope, payloadBytes, ct) => ArchiveRawPayloadAsync(envelope, payloadBytes, ct));
```

* Enable components individually with `UseMqttEventBridge(...)` or `UseMqttTokenRevocationSync(...)`, or supply a custom `IMqttEventSerializer` (for binary formats such as MessagePack or Protobuf).
* `MqttEventEnvelope` exposes `Topic`, `FullTopic`, `OriginNodeId`, `CorrelationId`, `TenantId`, `UserId`, `Language`, and `EventType`.
* `MqttTokenRevocationSync.IsRevoked` performs 100% local, zero-allocation lookups (fast-returning on an empty store and reading the local `ConcurrentDictionary` once populated). Call `RevokeAndPublishAsync(...)` to await broker confirmation on logout/compromise, or `FlushAsync()` to deterministically await queued background broadcasts from synchronous `Revoke(...)` calls.
* Retained revocations (`message.Retain == true`) are always applied even when `pipeline.node` matches the local `NodeId`, so a restarted node with a stable `NodeId` safely re-hydrates all active revocations it previously published.

## `MqttPipelineOptions` Reference

| Property | Type | Default | Purpose |
| :--- | :--- | :--- | :--- |
| `TopicPrefix` | `string` | `"beskar/pipelines"` | Root non-wildcard MQTT topic prefix. |
| `NodeId` | `string` | 32-char GUID (`128-bit`) | Local node identifier carried in `pipeline.node`. |
| `QualityOfService` | `QualityOfServiceType` | `AtLeastOnce` (QoS 1) | QoS level for outbound publishes and inbound subscriptions. |
| `HmacSecret` | `string?` | `null` | Primary shared secret (>= 32 UTF-8 bytes) enabling canonical HMAC signing/verification. |
| `HmacSecretBytes` | `ReadOnlyMemory<byte>` | `default` | Preferred raw-byte primary signing secret (>= 32 bytes). |
| `PreviousHmacSecrets` | `string[]` | `[]` | Previous UTF-8 secrets (>= 32 bytes each) accepted during zero-downtime key rotation. |
| `PreviousHmacSecretBytes` | `ReadOnlyMemory<byte>[]` | `[]` | Raw-byte previous secrets (>= 32 bytes each) accepted during key rotation. |
| `SignatureHeaderName` | `string` | `"x-beskar-signature"` | MQTT v5.0 User Property name carrying the canonical HMAC-SHA256 signature. |
| `MaxPayloadBytes` | `int` | `1_048_576` (1 MiB) | Maximum serialized outbound and verified inbound payload size in bytes. |
| `MaxEventAge` | `TimeSpan` | `5 minutes` | Replay window for signed incoming events based on `pipeline.ts` (`TimeSpan.Zero` disables age checks). |
| `MaxClockSkew` | `TimeSpan` | `30 seconds` | Allowed future clock skew for incoming signed `pipeline.ts` values. |
| `MaxTrackedEventNonces` | `int` | `10_000` | Bounded fail-closed replay-nonce cache capacity (`0` disables nonce deduplication). |
| `RequireEventReplayHeaders` | `bool` | `true` | Requires authenticated `pipeline.ts` and `pipeline.nonce` on signed incoming events when `MaxEventAge > 0`. |
| `IgnoreOwnNodeEvents` | `bool` | `true` | Ignores incoming events in `MqttEventSubscriber` whose `pipeline.node` matches `NodeId`. |
| `RetainRevocations` | `bool` | `true` | Publishes revocations with MQTT `Retain = true` so late-joining nodes auto-hydrate. |
| `MaxPendingRevocationPublishes` | `int` | `1024` | Bounded channel capacity for background broadcasts queued by synchronous `Revoke(...)`. |
| `MaxRevocationLifetime` | `TimeSpan` | `30 days` | Upper bound applied to MQTT v5.0 `MessageExpiryInterval` and incoming revocation `exp` values. |
| `MaxRevocationPublishRetries` | `int` | `3` | Retry count for transient background revocation publish failures. |
| `RevocationRetryBaseDelay` | `TimeSpan` | `50 ms` | Base delay for exponential backoff retries on background revocation publishes. |
| `OnRejectedMessage` | `Action<string, string>?` | `null` | Shielded callback invoked with `(topic, reason)` on rejected incoming messages. |
| `OnBackgroundPublishError` | `Action<string, Exception>?` | `null` | Shielded callback invoked with `(tokenId, exception)` on failed or queue-dropped background revocation publishes. |

## Canonical HMAC Signing, Replay Defense & Broker Governance

Attach `MqttPipelineServerGovernance` to `MqttServer` to reject unsigned, duplicate-signed, oversized, or tampered publishes under `{prefix}/#` at the broker (`NotAuthorized` / `QuotaExceeded`):

```csharp
// Pass MqttPipelineOptions directly (supports HmacSecretBytes, PreviousHmacSecrets, MaxPayloadBytes):
using var governance = new MqttPipelineServerGovernance(mqttServer, mqttOptions);

// Or pass primary + rotated secrets explicitly:
using var governanceRotated = new MqttPipelineServerGovernance(
   mqttServer,
   currentClusterSecret,
   previousHmacSecrets: [previousClusterSecret],
   topicPrefix: "beskar/pipelines");
```

* **Canonical `beskar-mqtt-v3` MAC**: Streams `beskar-mqtt-v3\0 || len(topic) || topic || len(payload) || payload || count || sorted(len(key) || key || len(value) || value)` across all non-signature MQTT v5.0 User Properties through `IncrementalHash.CreateHMAC(SHA256, key)`. Tampering, adding, or stripping any metadata header (`pipeline.node`, `pipeline.retain`, `pipeline.ttl`, `pipeline.tenant_id`, `pipeline.user_id`, `pipeline.ts`, `pipeline.nonce`, etc.) invalidates the signature, while wire-order reordering preserves validity.
* **Retention, revocation TTL & replay governance**: `MqttPipelineServerGovernance` enforces `Retain == false` and replay windows (`MaxEventAge` / `MaxClockSkew`) on `{prefix}/events/#`, and enforces exact `Retain` + `MessageExpiryInterval` coherence against signed `pipeline.retain`, `pipeline.ttl`, and payload `exp` on `{prefix}/revocations/#` so attackers cannot shorten retained revocation TTLs or poison event topics with retained messages.
* **Wait-free key ring & non-short-circuiting verification**: All MQTT components share a wait-free atomic reader-count gate (`MqttKeyRing`), evaluate primary and rotated keys without early-return timing leakage using `CryptographicOperations.FixedTimeEquals`, zero all key buffers on `Dispose`, and zero pooled serialization buffers before returning them to `ArrayPool<byte>.Shared`.
* **Fail-closed governance disposal**: `MqttPipelineServerGovernance.Dispose()` detaches the broker interceptor before draining and zeroing keys, and any in-flight intercept racing with disposal fails closed (`PubAckReasonCode.UnspecifiedError`).
* **Replay protection & QoS 1 redelivery safety**: `MqttExternalEventBridge` stamps `pipeline.retain`, `pipeline.ts`, and a 128-bit `pipeline.nonce` before signing; `MqttEventSubscriber` enforces `Retain == false`, `MaxEventAge`, `MaxClockSkew`, and a fail-closed, per-subscription-scoped nonce cache (`MaxTrackedEventNonces`) that rolls back the nonce if handler execution throws so broker QoS 1 redeliveries succeed. `MqttTokenRevocationSync` automatically re-subscribes on client reconnect (and exposes `ResubscribeAsync`) so retained revocations re-hydrate cleanly after broker restarts.
