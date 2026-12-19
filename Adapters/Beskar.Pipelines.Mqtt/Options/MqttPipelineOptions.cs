using System.Globalization;
using Beskar.Mqtt.Protocol.Enums;

namespace Beskar.Pipelines.Mqtt.Options;

/// <summary>
/// Configuration options for MQTT v5.0 distributed event bridging, subscriptions, and cluster token revocation sync.
/// </summary>
public sealed class MqttPipelineOptions
{
   /// <summary>Root MQTT topic prefix (defaults to <c>beskar/pipelines</c>).</summary>
   public string TopicPrefix { get; set; } = "beskar/pipelines";

   /// <summary>Unique identifier of the local cluster node used to prevent publish echo loops.</summary>
   public string NodeId { get; set; } = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..8];

   /// <summary>MQTT Quality of Service level for outbound publications and inbound subscriptions.</summary>
   public QualityOfServiceType QualityOfService { get; set; } = QualityOfServiceType.AtLeastOnce;

   /// <summary>Optional shared secret enabling topic-bound HMAC-SHA256 signing and constant-time verification.</summary>
   public string? HmacSecret { get; set; }

   /// <summary>MQTT v5.0 User Property name carrying the topic-bound HMAC-SHA256 signature.</summary>
   public string SignatureHeaderName { get; set; } = "x-beskar-signature";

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
