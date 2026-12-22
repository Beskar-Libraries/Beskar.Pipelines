using Microsoft.CodeAnalysis;

namespace Beskar.Pipelines.Generator;

public sealed partial class PipelineGenerator
{
   private const string CommandInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.ICommand`1";
   private const string QueryInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.IQuery`1";
   private const string StreamQueryInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.IStreamQuery`1";
   private const string EventInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.IEvent";
   private const string CommandHandlerInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.ICommandHandler`2";
   private const string QueryHandlerInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.IQueryHandler`2";
   private const string StreamQueryHandlerInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.IStreamQueryHandler`2";
   private const string EventHandlerInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.IEventHandler`1";
   private const string PipelineStageInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.IPipelineStage`2";
   private const string FailureFactoryInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.IPipelineFailureFactory`1";
   private const string ResultInspectableInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.IPipelineResultInspectable";
   private const string CacheKeyableInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.ICacheKeyable";
   private const string ValidatableInterfaceMetadata = "Beskar.Pipelines.Contracts.Interfaces.IValidatable";

   private const string AuthorizeAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.AuthorizeAttribute";
   private const string AllowAnonymousAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.AllowAnonymousAttribute";
   private const string PipelineAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.PipelineAttribute";
   private const string SkipPipelineStageAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.SkipPipelineStageAttribute";
   private const string RawPipelineAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.RawPipelineAttribute";
   private const string HttpEndpointAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.HttpEndpointAttribute";
   private const string FromRouteParamAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.FromRouteParamAttribute";
   private const string FromQueryParamAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.FromQueryParamAttribute";
   private const string FromHeaderParamAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.FromHeaderParamAttribute";
   private const string FromCookieParamAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.FromCookieParamAttribute";
   private const string FromFormParamAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.FromFormParamAttribute";
   private const string PipelineResultMetadata = "Beskar.Pipelines.Contracts.Models.PipelineResult`1";
   private const string PipelineUnitMetadata = "Beskar.Pipelines.Contracts.Models.PipelineUnit";
   private const string AspNetBindingHelperMetadata = "Beskar.Pipelines.AspNetCore.Http.PipelineHttpBindingHelper";
   private const string RateLimitAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.RateLimitAttribute";
   private const string TimeoutAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.PipelineTimeoutAttribute";
   private const string IdempotentAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.IdempotentAttribute";
   private const string ConcurrencyLimitAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.ConcurrencyLimitAttribute";
   private const string CacheResponseAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.CacheResponseAttribute";
   private const string RetryAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.PipelineRetryAttribute";
   private const string FeatureGateAttributeMetadata = "Beskar.Pipelines.FeatureFlags.Attributes.FeatureGateAttribute";
   private const string AuditedAttributeMetadata = "Beskar.Pipelines.Audit.Attributes.AuditedAttribute";
   private const string DistributedEventAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.DistributedEventAttribute";
   private const string PipelineStageAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.PipelineStageAttribute";
   private const string PipelineHandlerAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.PipelineHandlerAttribute";
   private const string PipelineModuleAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.PipelineModuleAttribute";
   private const string ExportPipelineStageAttributeMetadata = "Beskar.Pipelines.Contracts.Attributes.ExportPipelineStageAttribute";
   private const string SpanParsableInterfaceMetadata = "System.ISpanParsable`1";
   private const string SetsRequiredMembersAttributeMetadata = "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute";
   private const string InternalsVisibleToAttributeMetadata = "System.Runtime.CompilerServices.InternalsVisibleToAttribute";
   private const string ContractsAssemblySimpleName = "Beskar.Pipelines.Contracts";

   private static readonly string[] UnsupportedStreamAttributeMetadataNames =
   [
      RateLimitAttributeMetadata,
      ConcurrencyLimitAttributeMetadata,
      TimeoutAttributeMetadata,
      RetryAttributeMetadata,
      CacheResponseAttributeMetadata,
      IdempotentAttributeMetadata,
      FeatureGateAttributeMetadata,
      AuditedAttributeMetadata,
      PipelineAttributeMetadata,
      SkipPipelineStageAttributeMetadata,
      RawPipelineAttributeMetadata
   ];

   private static readonly string[] KnownStageMetadataNames =
   [
      "Beskar.Pipelines.Stages.ExceptionHandlingStage`2",
      "Beskar.Pipelines.Stages.MetricsStage`2",
      "Beskar.Pipelines.Stages.CorrelationStage`2",
      "Beskar.Pipelines.Stages.LanguageResolutionStage`2",
      "Beskar.Pipelines.Stages.TimeoutStage`2",
      "Beskar.Pipelines.Stages.RetryStage`2",
      "Beskar.Pipelines.Audit.Stages.AuditAuthorizationStage`2",
      "Beskar.Pipelines.Stages.AuthorizationStage`2",
      "Beskar.Pipelines.FeatureFlags.Stages.FeatureGateStage`2",
      "Beskar.Pipelines.Stages.ValidationStage`2",
      "Beskar.Pipelines.Stages.ConcurrencyLimitStage`2",
      "Beskar.Pipelines.Stages.RateLimitStage`2",
      "Beskar.Pipelines.Stages.ResponseCacheStage`2",
      "Beskar.Pipelines.Stages.IdempotencyStage`2",
      "Beskar.Pipelines.Audit.Stages.AuditStage`2"
   ];

   private static readonly SymbolDisplayFormat GlobalTypeFormat = new(
      globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
      typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
      genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
      miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
         | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
         | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

   private static readonly SymbolDisplayFormat GlobalOpenTypeNameFormat = new(
      globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
      typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
      genericsOptions: SymbolDisplayGenericsOptions.None,
      miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

   private static string GetMetadataName(INamedTypeSymbol symbol)
   {
      var original = symbol.OriginalDefinition;

      if (original.ContainingType is null)
      {
         var ns = original.ContainingNamespace is { IsGlobalNamespace: false }
            ? original.ContainingNamespace.ToDisplayString() + "."
            : string.Empty;

         return original.Arity > 0
            ? ns + original.Name + "`" + original.Arity
            : ns + original.Name;
      }

      var parts = new Stack<string>();

      for (var current = original; current is not null; current = current.ContainingType)
      {
         parts.Push(current.Arity > 0 ? current.Name + "`" + current.Arity : current.Name);
      }

      var rootNs = original.ContainingNamespace is { IsGlobalNamespace: false }
         ? original.ContainingNamespace.ToDisplayString() + "."
         : string.Empty;

      return rootNs + string.Join("+", parts);
   }

   private static bool HasMetadataName(INamedTypeSymbol? symbol, string metadataName)
      => symbol is not null && string.Equals(GetMetadataName(symbol), metadataName, StringComparison.Ordinal);
}
