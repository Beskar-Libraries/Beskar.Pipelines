using System.Globalization;

namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Immutable compile-time rate-limiting policy passed from generated dispatchers to rate-limiting stages.
/// </summary>
public sealed class RateLimitPolicy
{
   /// <summary>Initializes a rate-limit policy.</summary>
   public RateLimitPolicy(
      string bucket,
      int permits,
      int windowSeconds,
      bool partitionByPrincipal = true)
   {
      Bucket = bucket;
      Permits = Math.Max(1, permits);
      PermitsText = Permits.ToString(CultureInfo.InvariantCulture);
      WindowSeconds = Math.Max(1, windowSeconds);
      PartitionByPrincipal = partitionByPrincipal;
   }

   /// <summary>Logical rate-limit bucket name.</summary>
   public string Bucket { get; }

   /// <summary>Maximum permitted requests per window (clamped to at least 1).</summary>
   public int Permits { get; }

   /// <summary>Pre-formatted invariant string representation of <see cref="Permits"/> for zero-allocation response headers.</summary>
   public string PermitsText { get; }

   /// <summary>Window duration in seconds (clamped to at least 1).</summary>
   public int WindowSeconds { get; }

   /// <summary>Whether to partition buckets by authenticated user/tenant before falling back to remote address.</summary>
   public bool PartitionByPrincipal { get; }
}
