using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct DiscoveredCodeSpec(
   SequenceArray<HandlerSpec> Handlers,
   SequenceArray<StreamHandlerSpec> StreamHandlers,
   SequenceArray<EventHandlerSpec> EventHandlers,
   SequenceArray<DistributedEventSpec> DistributedEvents,
   SequenceArray<StageSpec> Stages);
