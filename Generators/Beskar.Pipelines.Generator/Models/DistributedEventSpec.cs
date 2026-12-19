namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct DistributedEventSpec(
   string EventTypeGlobalName,
   string Topic);
