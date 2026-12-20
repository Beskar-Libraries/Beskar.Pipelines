using System.Globalization;
using Beskar.Mqtt.Protocol.Enums;

namespace Beskar.Pipelines.Mqtt.Options;

/// <summary>
/// Configuration options for MQTT v5.0 distributed event bridging, subscriptions, and cluster token revocation sync.
/// </summary>
public sealed class MqttPipelineOptions
{
   /// <summary>Minimum required key length in bytes for MQTT HMAC-SHA256 signing and verification secrets (256 bits).</summary>
   public const int MinimumHmacSecretBytes = 32;

   /// <summary>Root MQTT topic prefix (defaults to <c>beskar/pipelines</c>).</summary>
   public string TopicPrefix { get; set; } = "beskar/pipelines";

   /// <summary>Unique identifier of the local cluster node used to prevent publish echo loops.</summary>
   public string NodeId { get; set; } = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

   /// <summary>MQTT Quality of Service level for outbound publications and inbound subscriptions.</summary>
   public QualityOfServiceType QualityOfService { get; set; } = QualityOfServiceType.AtLeastOnce;

   /// <summary>Optional primary shared secret (at least 32 UTF-8 bytes) enabling canonical topic-, payload-, and header-bound HMAC-SHA256 signing and verification.</summary>
   public string? HmacSecret { get; set; }

   /// <summary>Optional raw byte primary signing secret (at least 32 bytes), avoiding immutable managed string retention when provided.</summary>
   public ReadOnlyMemory<byte> HmacSecretBytes { get; set; }

   /// <summary>Optional previous shared secrets (each at least 32 UTF-8 bytes) accepted during verification for zero-downtime key rotation.</summary>
   public string[] PreviousHmacSecrets { get; set; } = [];

   /// <summary>Optional raw byte previous shared secrets (each at least 32 bytes) accepted during verification for zero-downtime key rotation.</summary>
   public ReadOnlyMemory<byte>[] PreviousHmacSecretBytes { get; set; } = [];

   /// <summary>MQTT v5.0 User Property name carrying the canonical HMAC-SHA256 signature.</summary>
   public string SignatureHeaderName { get; set; } = "x-beskar-signature";

   /// <summary>Maximum permitted MQTT payload size in bytes for outbound serialization and inbound verification (defaults to 1 MiB).</summary>
   public int MaxPayloadBytes { get; set; } = 1_048_576;

   /// <summary>Maximum allowed age for signed incoming distributed events based on <c>pipeline.ts</c>; set to <see cref="TimeSpan.Zero"/> to disable replay window validation (defaults to 5 minutes).</summary>
   public TimeSpan MaxEventAge { get; set; } = TimeSpan.FromMinutes(5);

   /// <summary>Maximum allowed future clock skew for signed incoming distributed events based on <c>pipeline.ts</c> (defaults to 30 seconds).</summary>
   public TimeSpan MaxClockSkew { get; set; } = TimeSpan.FromSeconds(30);

   /// <summary>Maximum number of active event replay nonces retained in memory per <see cref="Bridge.MqttEventSubscriber"/> (defaults to 10,000; set to 0 to disable nonce deduplication).</summary>
   public int MaxTrackedEventNonces { get; set; } = 10_000;

   /// <summary>When <see langword="true"/> and HMAC signing with a positive <see cref="MaxEventAge"/> is active, incoming distributed events must carry authenticated <c>pipeline.ts</c> and <c>pipeline.nonce</c> headers (defaults to <see langword="true"/>).</summary>
   public bool RequireEventReplayHeaders { get; set; } = true;

   /// <summary>Whether <see cref="Bridge.MqttEventSubscriber"/> ignores incoming events published by this same <see cref="NodeId"/>.</summary>
   public bool IgnoreOwnNodeEvents { get; set; } = true;

   /// <summary>Whether <see cref="Revocation.MqttTokenRevocationSync"/> publishes revocations as retained MQTT v5.0 messages so late-joining nodes auto-hydrate.</summary>
   public bool RetainRevocations { get; set; } = true;

   /// <summary>Maximum number of pending asynchronous revocation broadcasts queued from synchronous <c>Revoke</c> calls.</summary>
   public int MaxPendingRevocationPublishes { get; set; } = 1024;

   /// <summary>Upper bound applied to MQTT v5.0 revocation message expiry and incoming revocation lifetimes (defaults to 30 days).</summary>
   public TimeSpan MaxRevocationLifetime { get; set; } = TimeSpan.FromDays(30);

   /// <summary>Maximum number of retry attempts when a background revocation broadcast fails transiently (defaults to 3).</summary>
   public int MaxRevocationPublishRetries { get; set; } = 3;

   /// <summary>Base delay for exponential backoff retries when a background revocation broadcast fails (defaults to 50 ms).</summary>
   public TimeSpan RevocationRetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(50);

   /// <summary>Optional callback invoked with <c>(topic, reason)</c> when an incoming message fails verification or decoding.</summary>
   public Action<string, string>? OnRejectedMessage { get; set; }

   /// <summary>Optional callback invoked with <c>(tokenId, exception)</c> when a background revocation publish fails.</summary>
   public Action<string, Exception>? OnBackgroundPublishError { get; set; }
}
