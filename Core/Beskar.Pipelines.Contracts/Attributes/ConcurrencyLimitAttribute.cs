namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Attaches a compile-time bulkhead concurrency limit to a command or query to prevent overload and thread-pool starvation.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class ConcurrencyLimitAttribute(string bucket, int maxConcurrent) : Attribute
{
   /// <summary>Logical bulkhead bucket name.</summary>
   public string Bucket { get; } = bucket;

   /// <summary>Maximum number of concurrent in-flight executions permitted.</summary>
   public int MaxConcurrent { get; } = maxConcurrent;
}
