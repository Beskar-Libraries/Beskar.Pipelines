using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct CompilationCodeInfoSpec(
   string AssemblyIdentifier,
   bool HasAspNetCoreAdapter,
   SequenceArray<StageSpec> ExternalStages);
