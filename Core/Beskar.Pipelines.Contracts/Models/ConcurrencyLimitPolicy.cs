namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Immutable compile-time bulkhead concurrency policy attached to requests decorated with <c>[ConcurrencyLimit]</c>.
/// </summary>
public sealed class ConcurrencyLimitPolicy(string bucket, int maxConcurrent)
{
   /// <summary>Logical bulkhead bucket name.</summary>
   public string Bucket { get; } = bucket;

   /// <summary>Maximum permitted concurrent in-flight executions (clamped to at least 1).</summary>
   public int MaxConcurrent { get; } = Math.Max(1, maxConcurrent);
}
