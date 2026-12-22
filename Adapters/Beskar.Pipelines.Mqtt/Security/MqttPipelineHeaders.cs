namespace Beskar.Pipelines.Mqtt.Security;

internal static class MqttPipelineHeaders
{
   public static readonly byte[] JsonContentTypeUtf8 = "application/json"u8.ToArray();
   public static readonly byte[] NodeUtf8 = "pipeline.node"u8.ToArray();
   public static readonly byte[] CorrelationIdUtf8 = "pipeline.correlation_id"u8.ToArray();
   public static readonly byte[] TenantIdUtf8 = "pipeline.tenant_id"u8.ToArray();
   public static readonly byte[] UserIdUtf8 = "pipeline.user_id"u8.ToArray();
   public static readonly byte[] LanguageUtf8 = "pipeline.language"u8.ToArray();
   public static readonly byte[] EventTypeUtf8 = "pipeline.event_type"u8.ToArray();
   public static readonly byte[] TimestampUtf8 = "pipeline.ts"u8.ToArray();
   public static readonly byte[] NonceUtf8 = "pipeline.nonce"u8.ToArray();
   public static readonly byte[] RetainUtf8 = "pipeline.retain"u8.ToArray();
   public static readonly byte[] ExpiryIntervalUtf8 = "pipeline.ttl"u8.ToArray();
   public static readonly byte[] RetainTrueUtf8 = "1"u8.ToArray();
   public static readonly byte[] RetainFalseUtf8 = "0"u8.ToArray();
}
