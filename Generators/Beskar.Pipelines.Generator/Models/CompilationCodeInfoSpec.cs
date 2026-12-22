using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct CompilationCodeInfoSpec(
   string AssemblyIdentifier,
   bool HasAspNetCoreAdapter,
   bool UseGenericConvenienceAlias,
   SequenceArray<StageSpec> ExternalStages,
   SequenceArray<DistributedEventSpec> ReferencedDistributedEvents);
