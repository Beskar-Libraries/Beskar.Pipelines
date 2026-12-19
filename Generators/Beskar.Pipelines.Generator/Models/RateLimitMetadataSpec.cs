namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct RateLimitMetadataSpec(
   bool IsRequired,
   string Bucket,
   int Permits,
   int WindowSeconds,
   bool PartitionByPrincipal);
