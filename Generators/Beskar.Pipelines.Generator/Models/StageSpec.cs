using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct StageSpec(
   string OpenTypeGlobalName,
   string DisplayName,
   int Order,
   string? RequiredAttributeMetadataName,
   string? RequiredInterfaceMetadataName,
   bool OnlyWhenFailureFactory,
   bool RequiresFailureFactory,
   bool RequiresResultInspectable,
   bool HonorAllowAnonymous,
   SequenceArray<string> Pipelines,
   SequenceArray<string> ExcludedPipelines,
   bool IsBuiltIn,
   HandlerLifetimeKind Lifetime = HandlerLifetimeKind.Singleton,
   TypeConstraintSpec RequestConstraints = default,
   TypeConstraintSpec ResponseConstraints = default);
