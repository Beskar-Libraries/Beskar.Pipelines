# MQTT Adapter (`Beskar.Pipelines.Mqtt`)

`Beskar.Pipelines.Mqtt` bridges `[DistributedEvent]` messages across services and synchronizes session revocations cluster-wide over `Beskar.Mqtt` v5.0 (~17 µs end-to-end signed publish + verify over `Memory`).

## Topic Layout

| Topic | Retain | Purpose |
| :--- | :---: | :--- |
| `{prefix}/events/{topic}` | `false` | Forwards `[DistributedEvent("{topic}")]` payloads serialized via `IMqttEventSerializer` (`JsonContextMqttEventSerializer` for NativeAOT). |
| `{prefix}/revocations/{tokenId}` | `true` | Broadcasts `{"tid":"...","exp":unix}` revocations so peers reject compromised tokens immediately and late-joining nodes auto-hydrate active revocations. |

MQTT v5.0 User Properties carry `pipeline.node` (self-echo suppression), `pipeline.event_type`, `pipeline.correlation_id`, `pipeline.tenant_id`, `pipeline.user_id`, `pipeline.language`, and optional `x-beskar-signature`.

## Setup

```csharp
[DistributedEvent("orders/created")]
public sealed record OrderCreatedEvent(string OrderId, decimal Amount) : IEvent;

services
   .AddBeskarPipelines()
   .UseHmacAuthentication(auth => auth.SecretKey = sessionKey)
   .UseMqttCluster(mqttClient, AppJsonContext.Default, mqtt =>
   {
      mqtt.TopicPrefix = "beskar/pipelines";
      mqtt.NodeId = Environment.MachineName;
      mqtt.HmacSecret = clusterSecret;
   })
   .AddGeneratedPipelineHandlers();

// Start revocation hydration on startup
await provider.GetRequiredService<MqttTokenRevocationSync>().StartAsync();

// Subscribe to remote distributed events
var subscriber = provider.GetRequiredService<MqttEventSubscriber>();
await using var sub = await subscriber.SubscribeAsync<OrderCreatedEvent>(
   "orders/#",
   (envelope, evt, ct) => HandleRemoteOrderAsync(envelope, evt, ct));
```

Or enable individually with `UseMqttEventBridge(...)` or `UseMqttTokenRevocationSync(...)`. `MqttTokenRevocationSync.IsRevoked` stays 100% local (`1.18 ns / 0 B`); call `RevokeAndPublishAsync(...)` when you want to await broker confirmation on logout/compromise.

## Broker-Side HMAC Governance

Attach `MqttPipelineServerGovernance` to `MqttServer` to reject unsigned, duplicate-signed, or tampered publishes under `{prefix}/#` at the broker (`PubAckReasonCode.NotAuthorized`):

```csharp
using var governance = new MqttPipelineServerGovernance(mqttServer, clusterSecret, topicPrefix: "beskar/pipelines");
```

Signatures compute `HMACSHA256(key, topicUtf8 || 0x00 || payloadUtf8)`, verified via `CryptographicOperations.FixedTimeEquals`, with keys zeroed on `Dispose`.
