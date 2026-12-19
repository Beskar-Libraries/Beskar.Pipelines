using Microsoft.CodeAnalysis;

namespace Beskar.Pipelines.Generator;

public sealed partial class PipelineGenerator
{
   private const string DiagnosticCategory = "Beskar.Pipelines";

   private static readonly DiagnosticDescriptor DuplicateHandlerRule = new(
      id: "BP0001",
      title: "Duplicate command or query handler",
      messageFormat: "Request type '{0}' is handled by multiple handlers ('{1}' and '{2}'). Only one command or query handler is allowed per request type.",
      category: DiagnosticCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   private static readonly DiagnosticDescriptor InvalidStageDeclarationRule = new(
      id: "BP0002",
      title: "Invalid [PipelineStage] declaration",
      messageFormat: "Type '{0}' decorated with [PipelineStage] must be a non-abstract class with 2 type parameters implementing IPipelineStage<TRequest, TResponse>",
      category: DiagnosticCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   private static readonly DiagnosticDescriptor InvalidHandlerDeclarationRule = new(
      id: "BP0003",
      title: "Invalid pipeline handler declaration",
      messageFormat: "Handler type '{0}' must be a concrete, non-abstract, non-generic class",
      category: DiagnosticCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   private static readonly DiagnosticDescriptor MissingResponseContractRule = new(
      id: "BP0004",
      title: "Response type does not satisfy required stage contract",
      messageFormat: "Request '{0}' requires stage '{1}', but response type '{2}' does not satisfy its response contract constraint (for example, PipelineResult<T>)",
      category: DiagnosticCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   private static readonly DiagnosticDescriptor UnsafeResponseCacheKeyRule = new(
      id: "BP0005",
      title: "Cached request type cannot produce a unique cache key",
      messageFormat: "Request '{0}' uses [CacheResponse] with instance state but is not a record, does not implement ICacheKeyable, and does not override ToString(). Implement ICacheKeyable, convert it to a record, or override ToString() to avoid cross-request cache collisions.",
      category: DiagnosticCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   private static readonly DiagnosticDescriptor UnsupportedStreamControlRule = new(
      id: "BP0006",
      title: "Unsupported pipeline control on IStreamQuery",
      messageFormat: "Stream query '{0}' declares '{1}', which is not enforced on IStreamQuery<T> streams. Only [Authorize], [AllowAnonymous], and [HttpEndpoint] are applied to stream queries.",
      category: DiagnosticCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   private static readonly DiagnosticDescriptor InvalidHttpEndpointBindingRule = new(
      id: "BP0007",
      title: "Invalid [HttpEndpoint] parameter or body binding",
      messageFormat: "HTTP endpoint request '{0}' has an invalid binding configuration: {1}",
      category: DiagnosticCategory,
      defaultSeverity: DiagnosticSeverity.Error,
      isEnabledByDefault: true);

   private static readonly Dictionary<string, DiagnosticDescriptor> DiagnosticDescriptors = new(StringComparer.Ordinal)
   {
      [DuplicateHandlerRule.Id] = DuplicateHandlerRule,
      [InvalidStageDeclarationRule.Id] = InvalidStageDeclarationRule,
      [InvalidHandlerDeclarationRule.Id] = InvalidHandlerDeclarationRule,
      [MissingResponseContractRule.Id] = MissingResponseContractRule,
      [UnsafeResponseCacheKeyRule.Id] = UnsafeResponseCacheKeyRule,
      [UnsupportedStreamControlRule.Id] = UnsupportedStreamControlRule,
      [InvalidHttpEndpointBindingRule.Id] = InvalidHttpEndpointBindingRule
   };
}
