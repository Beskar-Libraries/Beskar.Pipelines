namespace Beskar.Pipelines.Observability;

/// <summary>
/// Immutable point-in-time snapshot of <see cref="PipelineMetrics"/> counters.
/// </summary>
public readonly record struct PipelineMetricsSnapshot(
   long TotalRequests,
   long AuthFailures,
   long RateLimitHits,
   long ValidationFailures,
   long Timeouts,
   long UnhandledExceptions,
   long IdempotentReplays,
   long Retries,
   long ConcurrencyRejections,
   long CacheHits);
