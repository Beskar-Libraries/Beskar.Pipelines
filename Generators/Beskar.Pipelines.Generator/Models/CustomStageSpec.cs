namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct CustomStageSpec(
   string OpenTypeGlobalName,
   HandlerLifetimeKind Lifetime);
