namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct EventHandlerSpec(
   string EventTypeGlobalName,
   string HandlerTypeGlobalName,
   string? DistributedTopic);
