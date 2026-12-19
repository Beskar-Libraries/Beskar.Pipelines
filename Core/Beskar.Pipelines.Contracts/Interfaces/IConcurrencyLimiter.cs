namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Pluggable bulkhead concurrency limiter preventing overload and thread-pool starvation.
/// </summary>
public interface IConcurrencyLimiter
{
   /// <summary>Attempts to enter a concurrency slot in <paramref name="bucket"/> up to <paramref name="maxConcurrent"/>.</summary>
   public bool TryEnter(string bucket, int maxConcurrent);

   /// <summary>Releases a previously acquired slot in <paramref name="bucket"/>.</summary>
   public void Exit(string bucket);
}
