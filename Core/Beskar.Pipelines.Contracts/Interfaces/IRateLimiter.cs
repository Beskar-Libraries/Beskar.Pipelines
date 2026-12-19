namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Pluggable rate limiter evaluated by the built-in rate-limiting stage.
/// </summary>
public interface IRateLimiter
{
   /// <summary>Attempts to acquire a permit for the given bucket and partition.</summary>
   public bool TryAcquire(
      string bucket,
      string partitionKey,
      int permits,
      int windowSeconds,
      out int remaining,
      out int retryAfterSeconds);
}
