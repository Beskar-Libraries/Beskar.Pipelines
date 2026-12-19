namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Immutable compile-time transient retry policy attached to requests decorated with <c>[PipelineRetry]</c>.
/// </summary>
public sealed class RetryPolicy(int maxAttempts, int baseDelayMilliseconds)
{
   /// <summary>Total maximum execution attempts including the initial try (clamped to at least 1).</summary>
   public int MaxAttempts { get; } = Math.Max(1, maxAttempts);

   /// <summary>Base backoff delay in milliseconds (clamped to at least 0).</summary>
   public int BaseDelayMilliseconds { get; } = Math.Max(0, baseDelayMilliseconds);
}
