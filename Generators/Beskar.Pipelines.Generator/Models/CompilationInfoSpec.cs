using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct CompilationInfoSpec(
   string AssemblyIdentifier,
   bool HasAspNetCoreAdapter,
   SequenceArray<StageSpec> BuiltInStages);
