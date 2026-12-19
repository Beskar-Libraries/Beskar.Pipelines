namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct IdempotencyMetadataSpec(
   bool IsRequired,
   int TtlSeconds,
   bool RequireKey,
   bool ValidatePayload = false);
