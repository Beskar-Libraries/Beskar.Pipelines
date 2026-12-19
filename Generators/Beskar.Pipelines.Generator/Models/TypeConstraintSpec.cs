using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct TypeConstraintSpec(
   TypeConstraintFlags Flags,
   SequenceArray<string> RequiredTypeGlobalNames);
