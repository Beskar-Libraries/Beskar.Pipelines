namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct ResponseCacheMetadataSpec(
   bool IsRequired,
   int TtlSeconds,
   bool VaryByLanguage,
   bool VaryByPrincipal,
   bool HasUnsafeCacheKey = false);
