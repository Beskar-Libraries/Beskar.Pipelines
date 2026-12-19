namespace Beskar.Pipelines.DependencyInjection;

/// <summary>
/// Core options controlling <c>Beskar.Pipelines</c> context pooling, in-memory store bounds, and telemetry collection.
/// </summary>
public sealed class PipelineOptions
{
   /// <summary>Maximum number of pooled <c>PipelineContext</c> instances retained for reuse.</summary>
   public int MaxPooledContexts { get; set; } = 1024;

   /// <summary>Maximum number of entries retained by the default <c>InMemoryResponseCache</c>.</summary>
   public int MaxResponseCacheEntries { get; set; } = 20_000;

   /// <summary>Maximum number of entries retained by the default <c>InMemoryIdempotencyStore</c>.</summary>
   public int MaxIdempotencyEntries { get; set; } = 50_000;

   /// <summary>Maximum number of partition buckets retained by the default <c>FixedWindowRateLimiter</c>.</summary>
   public int MaxRateLimitKeys { get; set; } = 100_000;

   /// <summary>Maximum number of active revoked token IDs retained by the default <c>InMemoryTokenRevocationStore</c>.</summary>
   public int MaxRevokedTokens { get; set; } = 100_000;

   /// <summary>Whether OpenTelemetry and atomic <c>PipelineMetrics</c> collection is enabled.</summary>
   public bool EnableMetrics { get; set; } = true;
}
