using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct TypeTraitsSpec(
   bool IsReferenceType,
   bool IsNonNullableValueType,
   bool IsUnmanagedType,
   bool HasPublicParameterlessConstructor,
   bool IsNullableAnnotated,
   SequenceArray<string> AssignableTypeGlobalNames);
