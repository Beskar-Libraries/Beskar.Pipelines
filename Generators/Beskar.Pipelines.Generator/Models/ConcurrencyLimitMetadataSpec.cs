namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct ConcurrencyLimitMetadataSpec(
   bool IsRequired,
   string Bucket,
   int MaxConcurrent);
