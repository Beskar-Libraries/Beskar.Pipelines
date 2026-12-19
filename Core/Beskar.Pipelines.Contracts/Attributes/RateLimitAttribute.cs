namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Attaches a compile-time rate-limiting policy to a command or query.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RateLimitAttribute(string bucket, int permits, int windowSeconds) : Attribute
{
   /// <summary>Logical rate-limit bucket name.</summary>
   public string Bucket { get; } = bucket;

   /// <summary>Maximum allowed requests per window.</summary>
   public int Permits { get; } = permits;

   /// <summary>Fixed window duration in seconds.</summary>
   public int WindowSeconds { get; } = windowSeconds;

   /// <summary>Whether to partition limits by authenticated principal before falling back to remote address.</summary>
   public bool PartitionByPrincipal { get; init; } = true;
}
