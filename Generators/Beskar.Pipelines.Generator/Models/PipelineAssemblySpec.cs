using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct PipelineAssemblySpec(
   string AssemblyIdentifier,
   bool HasAspNetCoreAdapter,
   bool UseGenericConvenienceAlias,
   SequenceArray<HandlerSpec> Handlers,
   SequenceArray<StreamHandlerSpec> StreamHandlers,
   SequenceArray<EventGroupSpec> EventGroups,
   SequenceArray<StageSpec> Stages,
   SequenceArray<CustomStageSpec> CustomStages);
