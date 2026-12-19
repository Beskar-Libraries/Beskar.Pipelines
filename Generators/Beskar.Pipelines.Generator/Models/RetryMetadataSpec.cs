namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct RetryMetadataSpec(
   bool IsRequired,
   int MaxAttempts,
   int BaseDelayMilliseconds,
   int MaxJitterMilliseconds = -1);
