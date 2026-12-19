namespace Beskar.Pipelines.Mqtt.Bridge;

/// <summary>
/// Metadata envelope extracted from MQTT v5.0 User Properties on an incoming distributed pipeline event.
/// </summary>
public sealed record MqttEventEnvelope(
   string Topic,
   string FullTopic,
   string? OriginNodeId,
   string? CorrelationId,
   string? TenantId,
   string? UserId,
   string? Language,
   string? EventType);
