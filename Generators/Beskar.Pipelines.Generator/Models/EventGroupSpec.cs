using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct EventGroupSpec(
   string EventTypeGlobalName,
   string? DistributedTopic,
   SequenceArray<EventHandlerRegistrationSpec> Handlers);
