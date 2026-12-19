namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Enables deterministic exponential-backoff retries on transient <c>PipelineErrorKind.Unavailable</c> failures.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class PipelineRetryAttribute(int maxAttempts = 3, int baseDelayMilliseconds = 50) : Attribute
{
   /// <summary>Total maximum execution attempts including the initial try.</summary>
   public int MaxAttempts { get; } = maxAttempts;

   /// <summary>Base delay in milliseconds doubled on each retry attempt.</summary>
   public int BaseDelayMilliseconds { get; } = baseDelayMilliseconds;
}
