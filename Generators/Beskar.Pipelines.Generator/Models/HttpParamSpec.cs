namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct HttpParamSpec(
   string ParameterName,
   string PropertyName,
   string WireName,
   HttpParamSource Source,
   HttpScalarKind ScalarKind,
   string TypeGlobalName,
   bool IsNullable,
   bool HasDefaultValue,
   string DefaultLiteral,
   bool IsConstructorParameter,
   bool CanAssignAfterConstruction = true,
   bool CanAssignInWithExpression = true);
