using System.Collections.Immutable;
using System.Globalization;
using Beskar.Pipelines.Generator.Helpers.Diagnostics;
using Beskar.Pipelines.Generator.Helpers.Memory;
using Beskar.Pipelines.Generator.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Beskar.Pipelines.Generator;

public sealed partial class PipelineGenerator
{
   private static bool IsCandidateNode(SyntaxNode node)
      => node is TypeDeclarationSyntax typeDecl
         && (typeDecl.BaseList is not null || typeDecl.AttributeLists.Count > 0);

   private static DiscoveredItemSpec? TransformCandidate(GeneratorSyntaxContext context, CancellationToken ct)
   {
      ct.ThrowIfCancellationRequested();

      if (context.Node is not TypeDeclarationSyntax typeDecl)
      {
         return null;
      }

      if (context.SemanticModel.GetDeclaredSymbol(typeDecl, ct) is not INamedTypeSymbol symbol)
      {
         return null;
      }

      var handlers = new List<HandlerSpec>();
      var streamHandlers = new List<StreamHandlerSpec>();
      var eventHandlers = new List<EventHandlerSpec>();
      var distributedEvents = new List<DistributedEventSpec>();
      var stages = new List<StageSpec>();
      var diagnostics = new List<DiagnosticSpec>();

      var stageAttr = FindAttribute(symbol, PipelineStageAttributeMetadata);

      if (stageAttr is not null)
      {
         TryExtractStage(symbol, stageAttr, isBuiltIn: false, stages, diagnostics);
      }

      var distAttr = FindAttribute(symbol, DistributedEventAttributeMetadata);

      if (distAttr is not null && ImplementsInterface(symbol, EventInterfaceMetadata))
      {
         var topic = ExtractFirstStringArg(distAttr);

         if (!string.IsNullOrWhiteSpace(topic))
         {
            distributedEvents.Add(new DistributedEventSpec(
               symbol.ToDisplayString(GlobalTypeFormat),
               topic!));
         }
      }

      if (symbol.TypeKind == TypeKind.Class)
      {
         var allInterfaces = symbol.AllInterfaces;
         var implementsAnyHandler = false;

         for (var i = 0; i < allInterfaces.Length; i++)
         {
            var iface = allInterfaces[i];

            if (HasMetadataName(iface, CommandHandlerInterfaceMetadata)
               || HasMetadataName(iface, QueryHandlerInterfaceMetadata)
               || HasMetadataName(iface, StreamQueryHandlerInterfaceMetadata)
               || HasMetadataName(iface, EventHandlerInterfaceMetadata))
            {
               implementsAnyHandler = true;
               break;
            }
         }

         if (implementsAnyHandler)
         {
            var location = LocationSpec.FromLocation(typeDecl.Identifier.GetLocation());

            if (symbol.IsAbstract || symbol.IsGenericType)
            {
               diagnostics.Add(new DiagnosticSpec(
                  InvalidHandlerDeclarationRule.Id,
                  [symbol.Name],
                  location));
            }
            else
            {
               var handlerGlobal = symbol.ToDisplayString(GlobalTypeFormat);
               var lifetime = ExtractHandlerLifetime(symbol);

               for (var i = 0; i < allInterfaces.Length; i++)
               {
                  ct.ThrowIfCancellationRequested();
                  var iface = allInterfaces[i];

                  if (HasMetadataName(iface, CommandHandlerInterfaceMetadata) && iface.TypeArguments.Length == 2)
                  {
                     handlers.Add(BuildHandlerSpec(
                        RequestKind.Command,
                        lifetime,
                        handlerGlobal,
                        iface.TypeArguments[0],
                        iface.TypeArguments[1],
                        location));
                  }
                  else if (HasMetadataName(iface, QueryHandlerInterfaceMetadata) && iface.TypeArguments.Length == 2)
                  {
                     handlers.Add(BuildHandlerSpec(
                        RequestKind.Query,
                        lifetime,
                        handlerGlobal,
                        iface.TypeArguments[0],
                        iface.TypeArguments[1],
                        location));
                  }
                  else if (HasMetadataName(iface, StreamQueryHandlerInterfaceMetadata) && iface.TypeArguments.Length == 2)
                  {
                     var queryType = iface.TypeArguments[0];
                     var itemType = iface.TypeArguments[1];
                     var streamAuth = ExtractStreamQueryMetadata(queryType, out var queryAttrs, out var queryIfaces);
                     var httpEndpoint = ExtractHttpEndpointSpec(queryType, itemType, isStreamQuery: true);

                     streamHandlers.Add(new StreamHandlerSpec(
                        lifetime,
                        IsPubliclyAccessible(queryType) && IsPubliclyAccessible(itemType),
                        handlerGlobal,
                        queryType.ToDisplayString(GlobalTypeFormat),
                        queryType.Name,
                        itemType.ToDisplayString(GlobalTypeFormat),
                        new SequenceArray<string>(queryAttrs),
                        new SequenceArray<string>(queryIfaces),
                        streamAuth,
                        httpEndpoint,
                        location));
                  }
                  else if (HasMetadataName(iface, EventHandlerInterfaceMetadata) && iface.TypeArguments.Length == 1)
                  {
                     var eventType = iface.TypeArguments[0];
                     var eventTopic = eventType is INamedTypeSymbol eventNamed
                        ? ExtractDistributedTopic(eventNamed)
                        : null;

                     eventHandlers.Add(new EventHandlerSpec(
                        eventType.ToDisplayString(GlobalTypeFormat),
                        handlerGlobal,
                        eventTopic));
                  }
               }
            }
         }
      }

      if (handlers.Count == 0
         && streamHandlers.Count == 0
         && eventHandlers.Count == 0
         && distributedEvents.Count == 0
         && stages.Count == 0
         && diagnostics.Count == 0)
      {
         return null;
      }

      return new DiscoveredItemSpec(
         new SequenceArray<HandlerSpec>(handlers.ToArray()),
         new SequenceArray<StreamHandlerSpec>(streamHandlers.ToArray()),
         new SequenceArray<EventHandlerSpec>(eventHandlers.ToArray()),
         new SequenceArray<DistributedEventSpec>(distributedEvents.ToArray()),
         new SequenceArray<StageSpec>(stages.ToArray()),
         new SequenceArray<DiagnosticSpec>(diagnostics.ToArray()));
   }

   private static CompilationInfoSpec DiscoverCompilationInfo(Compilation compilation, CancellationToken ct)
   {
      var moduleOverride = ExtractAssemblyModuleName(compilation);
      var assemblyIdentifier = TrySanitizeAssemblyIdentifier(moduleOverride, out var overrideId)
         ? overrideId
         : (TrySanitizeAssemblyIdentifier(compilation.AssemblyName, out var asmId) ? asmId : "Assembly");

      var hasAspNetCoreAdapter = compilation.GetTypeByMetadataName(AspNetBindingHelperMetadata) is not null;
      var list = new List<StageSpec>(KnownStageMetadataNames.Length);
      var ignoredDiagnostics = new List<DiagnosticSpec>();

      for (var i = 0; i < KnownStageMetadataNames.Length; i++)
      {
         ct.ThrowIfCancellationRequested();
         var symbol = compilation.GetTypeByMetadataName(KnownStageMetadataNames[i]);

         if (symbol is null)
         {
            continue;
         }

         var attr = FindAttribute(symbol, PipelineStageAttributeMetadata);

         if (attr is null)
         {
            continue;
         }

         TryExtractStage(symbol, attr, isBuiltIn: true, list, ignoredDiagnostics);
      }

      DiscoverExportedStages(compilation.Assembly, list, ignoredDiagnostics, ct);

      foreach (var referencedAssembly in compilation.SourceModule.ReferencedAssemblySymbols)
      {
         ct.ThrowIfCancellationRequested();
         DiscoverExportedStages(referencedAssembly, list, ignoredDiagnostics, ct);
      }

      return new CompilationInfoSpec(assemblyIdentifier, hasAspNetCoreAdapter, new SequenceArray<StageSpec>(list.ToArray()));
   }

   private static void DiscoverExportedStages(
      IAssemblySymbol assembly,
      List<StageSpec> stages,
      List<DiagnosticSpec> ignoredDiagnostics,
      CancellationToken ct)
   {
      var attrs = assembly.GetAttributes();

      for (var i = 0; i < attrs.Length; i++)
      {
         ct.ThrowIfCancellationRequested();
         var attr = attrs[i];

         if (attr.AttributeClass is null
            || !HasMetadataName(attr.AttributeClass, ExportPipelineStageAttributeMetadata)
            || attr.ConstructorArguments.Length == 0
            || attr.ConstructorArguments[0].Value is not INamedTypeSymbol rawStageSymbol)
         {
            continue;
         }

         var stageSymbol = rawStageSymbol.IsUnboundGenericType
            ? rawStageSymbol.OriginalDefinition
            : rawStageSymbol;

         var stageAttr = FindAttribute(stageSymbol, PipelineStageAttributeMetadata);

         if (stageAttr is null)
         {
            continue;
         }

         TryExtractStage(stageSymbol, stageAttr, isBuiltIn: false, stages, ignoredDiagnostics);
      }
   }

   private static MaybeSpec<PipelineAssemblySpec> BuildAssemblySpec(
      ImmutableArray<DiscoveredItemSpec> discovered,
      CompilationInfoSpec compilationInfo,
      CancellationToken ct)
   {
      using var diagBuilder = DiagnosticBuilder<PipelineAssemblySpec>.Create();

      var builtInStages = compilationInfo.BuiltInStages;
      var allHandlers = new List<HandlerSpec>();
      var allStreamHandlers = new List<StreamHandlerSpec>();
      var allEventHandlers = new List<EventHandlerSpec>();
      var allDistributedEvents = new List<DistributedEventSpec>();
      var stageMap = new Dictionary<string, StageSpec>(StringComparer.Ordinal);
      var customStages = new List<CustomStageSpec>();
      var hasLocalCustomStages = false;

      for (var i = 0; i < builtInStages.Length; i++)
      {
         var st = builtInStages[i];

         if (!stageMap.ContainsKey(st.OpenTypeGlobalName))
         {
            stageMap[st.OpenTypeGlobalName] = st;

            if (!st.IsBuiltIn)
            {
               customStages.Add(new CustomStageSpec(st.OpenTypeGlobalName, st.Lifetime));
            }
         }
      }

      for (var i = 0; i < discovered.Length; i++)
      {
         ct.ThrowIfCancellationRequested();
         var item = discovered[i];

         for (var j = 0; j < item.Diagnostics.Length; j++)
         {
            var d = item.Diagnostics[j];
            diagBuilder.Add(d.DiagnosticId, d.Location?.ToLocation(), d.Arguments.Array);
         }

         for (var j = 0; j < item.Handlers.Length; j++)
         {
            allHandlers.Add(item.Handlers[j]);
         }

         for (var j = 0; j < item.StreamHandlers.Length; j++)
         {
            allStreamHandlers.Add(item.StreamHandlers[j]);
         }

         for (var j = 0; j < item.EventHandlers.Length; j++)
         {
            allEventHandlers.Add(item.EventHandlers[j]);
         }

         for (var j = 0; j < item.DistributedEvents.Length; j++)
         {
            allDistributedEvents.Add(item.DistributedEvents[j]);
         }

         for (var j = 0; j < item.Stages.Length; j++)
         {
            var st = item.Stages[j];

            if (!stageMap.ContainsKey(st.OpenTypeGlobalName))
            {
               stageMap[st.OpenTypeGlobalName] = st;

               if (!st.IsBuiltIn)
               {
                  hasLocalCustomStages = true;
                  customStages.Add(new CustomStageSpec(st.OpenTypeGlobalName, st.Lifetime));
               }
            }
         }
      }

      var sortedStages = new List<StageSpec>(stageMap.Values);
      sortedStages.Sort(static (a, b) =>
      {
         var cmp = a.Order.CompareTo(b.Order);
         return cmp != 0 ? cmp : string.CompareOrdinal(a.OpenTypeGlobalName, b.OpenTypeGlobalName);
      });

      var validHandlers = new List<HandlerSpec>(allHandlers.Count);
      var seenRequests = new Dictionary<string, HandlerSpec>(StringComparer.Ordinal);

      for (var i = 0; i < allHandlers.Count; i++)
      {
         ct.ThrowIfCancellationRequested();
         var h = allHandlers[i];

         if (seenRequests.TryGetValue(h.RequestTypeGlobalName, out var existing))
         {
            if (string.Equals(existing.HandlerTypeGlobalName, h.HandlerTypeGlobalName, StringComparison.Ordinal))
            {
               continue;
            }

            diagBuilder.Add(
               DuplicateHandlerRule.Id,
               h.Location?.ToLocation(),
               h.RequestDisplayName,
               existing.HandlerTypeGlobalName,
               h.HandlerTypeGlobalName);
            continue;
         }

         seenRequests[h.RequestTypeGlobalName] = h;

         var stageMismatch = false;

         for (var s = 0; s < sortedStages.Count; s++)
         {
            var st = sortedStages[s];

            if (!StageAppliesTo(in st, in h))
            {
               continue;
            }

            if ((st.RequiresFailureFactory && !h.ResponseImplementsFailureFactory)
               || (st.RequiresResultInspectable && !h.ResponseImplementsResultInspectable))
            {
               diagBuilder.Add(
                  MissingResponseContractRule.Id,
                  h.Location?.ToLocation(),
                  h.RequestDisplayName,
                  st.DisplayName,
                  h.ResponseDisplayName);
               stageMismatch = true;
            }
         }

         if (h.ResponseCache.IsRequired && h.ResponseCache.HasUnsafeCacheKey)
         {
            diagBuilder.Add(
               UnsafeResponseCacheKeyRule.Id,
               h.Location?.ToLocation(),
               h.RequestDisplayName);
            stageMismatch = true;
         }

         if (!stageMismatch)
         {
            validHandlers.Add(h with { Location = null });
         }
      }

      validHandlers.Sort(static (a, b) => string.CompareOrdinal(a.RequestTypeGlobalName, b.RequestTypeGlobalName));

      var validStreamHandlers = new List<StreamHandlerSpec>(allStreamHandlers.Count);
      var seenStreams = new Dictionary<string, StreamHandlerSpec>(StringComparer.Ordinal);

      for (var i = 0; i < allStreamHandlers.Count; i++)
      {
         var sh = allStreamHandlers[i];

         if (seenStreams.TryGetValue(sh.QueryTypeGlobalName, out var existing))
         {
            if (string.Equals(existing.HandlerTypeGlobalName, sh.HandlerTypeGlobalName, StringComparison.Ordinal))
            {
               continue;
            }

            diagBuilder.Add(
               DuplicateHandlerRule.Id,
               sh.Location?.ToLocation(),
               sh.QueryDisplayName,
               existing.HandlerTypeGlobalName,
               sh.HandlerTypeGlobalName);
            continue;
         }

         seenStreams[sh.QueryTypeGlobalName] = sh;

         HashSet<string>? reportedControls = null;
         var queryAttrs = sh.QueryAttributeMetadataNames.Array;

         for (var a = 0; a < queryAttrs.Length; a++)
         {
            var attrMeta = queryAttrs[a];

            if (!IsUnsupportedStreamAttribute(attrMeta, sortedStages))
            {
               continue;
            }

            reportedControls ??= new HashSet<string>(StringComparer.Ordinal);

            if (reportedControls.Add(attrMeta))
            {
               diagBuilder.Add(
                  UnsupportedStreamControlRule.Id,
                  sh.Location?.ToLocation(),
                  sh.QueryDisplayName,
                  FormatControlDisplayName(attrMeta, isAttribute: true));
            }
         }

         var queryIfaces = sh.QueryInterfaceMetadataNames.Array;

         for (var f = 0; f < queryIfaces.Length; f++)
         {
            var ifaceMeta = queryIfaces[f];

            if (!IsUnsupportedStreamInterface(ifaceMeta, sortedStages))
            {
               continue;
            }

            reportedControls ??= new HashSet<string>(StringComparer.Ordinal);

            if (reportedControls.Add(ifaceMeta))
            {
               diagBuilder.Add(
                  UnsupportedStreamControlRule.Id,
                  sh.Location?.ToLocation(),
                  sh.QueryDisplayName,
                  FormatControlDisplayName(ifaceMeta, isAttribute: false));
            }
         }

         if (reportedControls is null)
         {
            validStreamHandlers.Add(sh with { Location = null });
         }
      }

      validStreamHandlers.Sort(static (a, b) => string.CompareOrdinal(a.QueryTypeGlobalName, b.QueryTypeGlobalName));

      var eventGroupMap = new Dictionary<string, (string? Topic, List<string> Handlers)>(StringComparer.Ordinal);

      for (var i = 0; i < allDistributedEvents.Count; i++)
      {
         var de = allDistributedEvents[i];

         if (!eventGroupMap.TryGetValue(de.EventTypeGlobalName, out var entry))
         {
            eventGroupMap[de.EventTypeGlobalName] = (de.Topic, new List<string>());
         }
         else if (entry.Topic is null)
         {
            eventGroupMap[de.EventTypeGlobalName] = (de.Topic, entry.Handlers);
         }
      }

      for (var i = 0; i < allEventHandlers.Count; i++)
      {
         var eh = allEventHandlers[i];

         if (!eventGroupMap.TryGetValue(eh.EventTypeGlobalName, out var entry))
         {
            entry = (eh.DistributedTopic, new List<string>());
            eventGroupMap[eh.EventTypeGlobalName] = entry;
         }
         else if (entry.Topic is null && eh.DistributedTopic is not null)
         {
            entry = (eh.DistributedTopic, entry.Handlers);
            eventGroupMap[eh.EventTypeGlobalName] = entry;
         }

         if (!entry.Handlers.Contains(eh.HandlerTypeGlobalName))
         {
            entry.Handlers.Add(eh.HandlerTypeGlobalName);
         }
      }

      var eventGroups = new List<EventGroupSpec>(eventGroupMap.Count);

      foreach (var pair in eventGroupMap)
      {
         pair.Value.Handlers.Sort(StringComparer.Ordinal);
         eventGroups.Add(new EventGroupSpec(
            pair.Key,
            pair.Value.Topic,
            new SequenceArray<string>(pair.Value.Handlers.ToArray())));
      }

      eventGroups.Sort(static (a, b) => string.CompareOrdinal(a.EventTypeGlobalName, b.EventTypeGlobalName));
      customStages.Sort(static (a, b) => string.CompareOrdinal(a.OpenTypeGlobalName, b.OpenTypeGlobalName));

      if (validHandlers.Count == 0
         && validStreamHandlers.Count == 0
         && eventGroups.Count == 0
         && !hasLocalCustomStages)
      {
         return diagBuilder.Build();
      }

      var spec = new PipelineAssemblySpec(
         compilationInfo.AssemblyIdentifier,
         compilationInfo.HasAspNetCoreAdapter,
         new SequenceArray<HandlerSpec>(validHandlers.ToArray()),
         new SequenceArray<StreamHandlerSpec>(validStreamHandlers.ToArray()),
         new SequenceArray<EventGroupSpec>(eventGroups.ToArray()),
         new SequenceArray<StageSpec>(sortedStages.ToArray()),
         new SequenceArray<CustomStageSpec>(customStages.ToArray()));

      return diagBuilder.Build(spec);
   }

   internal static bool StageAppliesTo(in StageSpec stage, in HandlerSpec handler)
   {
      if (handler.AllowAnonymous && stage.HonorAllowAnonymous)
      {
         return false;
      }

      var skipped = handler.SkippedStageOpenGlobalNames.Array;

      for (var i = 0; i < skipped.Length; i++)
      {
         if (string.Equals(skipped[i], stage.OpenTypeGlobalName, StringComparison.Ordinal))
         {
            return false;
         }
      }

      var excludedPipelines = stage.ExcludedPipelines.Array;

      for (var i = 0; i < excludedPipelines.Length; i++)
      {
         if (string.Equals(excludedPipelines[i], handler.PipelineName, StringComparison.OrdinalIgnoreCase))
         {
            return false;
         }
      }

      var targetPipelines = stage.Pipelines.Array;

      if (targetPipelines.Length > 0)
      {
         var matchedPipeline = false;

         for (var i = 0; i < targetPipelines.Length; i++)
         {
            if (string.Equals(targetPipelines[i], handler.PipelineName, StringComparison.OrdinalIgnoreCase))
            {
               matchedPipeline = true;
               break;
            }
         }

         if (!matchedPipeline)
         {
            return false;
         }
      }

      var isExplicitlyOptedIn = stage.RequiredAttributeMetadataName is not null
         || stage.RequiredInterfaceMetadataName is not null
         || targetPipelines.Length > 0;

      if (handler.IsRawPipeline && !isExplicitlyOptedIn)
      {
         return false;
      }

      if (stage.OnlyWhenFailureFactory && !handler.ResponseImplementsFailureFactory)
      {
         return false;
      }

      if (stage.RequiredAttributeMetadataName is not null)
      {
         var attrs = handler.RequestAttributeMetadataNames.Array;
         var found = false;

         for (var i = 0; i < attrs.Length; i++)
         {
            if (string.Equals(attrs[i], stage.RequiredAttributeMetadataName, StringComparison.Ordinal))
            {
               found = true;
               break;
            }
         }

         if (!found)
         {
            return false;
         }
      }

      if (stage.RequiredInterfaceMetadataName is not null)
      {
         var ifaces = handler.RequestInterfaceMetadataNames.Array;
         var found = false;

         for (var i = 0; i < ifaces.Length; i++)
         {
            if (string.Equals(ifaces[i], stage.RequiredInterfaceMetadataName, StringComparison.Ordinal))
            {
               found = true;
               break;
            }
         }

         if (!found)
         {
            return false;
         }
      }

      return true;
   }

   private static void TryExtractStage(
      INamedTypeSymbol symbol,
      AttributeData attr,
      bool isBuiltIn,
      List<StageSpec> stages,
      List<DiagnosticSpec> diagnostics)
   {
      var location = symbol.Locations.Length > 0 ? LocationSpec.FromLocation(symbol.Locations[0]) : null;

      if (symbol.TypeKind != TypeKind.Class
         || symbol.IsAbstract
         || symbol.Arity != 2
         || !ImplementsInterface(symbol, PipelineStageInterfaceMetadata))
      {
         diagnostics.Add(new DiagnosticSpec(
            InvalidStageDeclarationRule.Id,
            [symbol.Name],
            location));
         return;
      }

      var order = 0;

      if (attr.ConstructorArguments.Length > 0 && attr.ConstructorArguments[0].Value is int parsedOrder)
      {
         order = parsedOrder;
      }

      string? requiredAttrMetadata = null;
      string? requiredIfaceMetadata = null;
      var onlyWhenFailureFactory = false;
      var honorAllowAnonymous = false;
      var stageLifetime = HandlerLifetimeKind.Singleton;
      var pipelines = Array.Empty<string>();
      var excludedPipelines = Array.Empty<string>();

      for (var i = 0; i < attr.NamedArguments.Length; i++)
      {
         var named = attr.NamedArguments[i];

         if (string.Equals(named.Key, "Lifetime", StringComparison.Ordinal)
            && named.Value.Value is int rawLifetime)
         {
            stageLifetime = rawLifetime switch
            {
               1 => HandlerLifetimeKind.Scoped,
               2 => HandlerLifetimeKind.Transient,
               _ => HandlerLifetimeKind.Singleton
            };
         }
         else if (string.Equals(named.Key, "RequiresAttribute", StringComparison.Ordinal)
            && named.Value.Value is INamedTypeSymbol reqAttrSymbol)
         {
            requiredAttrMetadata = GetMetadataName(reqAttrSymbol);
         }
         else if (string.Equals(named.Key, "RequiresInterface", StringComparison.Ordinal)
            && named.Value.Value is INamedTypeSymbol reqIfaceSymbol)
         {
            requiredIfaceMetadata = GetMetadataName(reqIfaceSymbol);
         }
         else if (string.Equals(named.Key, "OnlyWhenFailureFactory", StringComparison.Ordinal)
            && named.Value.Value is bool flag)
         {
            onlyWhenFailureFactory = flag;
         }
         else if (string.Equals(named.Key, "HonorAllowAnonymous", StringComparison.Ordinal)
            && named.Value.Value is bool allowAnon)
         {
            honorAllowAnonymous = allowAnon;
         }
         else if (string.Equals(named.Key, "Pipelines", StringComparison.Ordinal))
         {
            pipelines = ExtractStringArray(named.Value);
         }
         else if (string.Equals(named.Key, "ExcludedPipelines", StringComparison.Ordinal))
         {
            excludedPipelines = ExtractStringArray(named.Value);
         }
      }

      var requiresFailureFactory = false;
      var requiresResultInspectable = false;
      var responseParam = symbol.TypeParameters[1];

      for (var i = 0; i < responseParam.ConstraintTypes.Length; i++)
      {
         if (responseParam.ConstraintTypes[i] is INamedTypeSymbol constraintNamed)
         {
            if (HasMetadataName(constraintNamed, FailureFactoryInterfaceMetadata))
            {
               requiresFailureFactory = true;
            }
            else if (HasMetadataName(constraintNamed, ResultInspectableInterfaceMetadata))
            {
               requiresResultInspectable = true;
            }
         }
      }

      stages.Add(new StageSpec(
         symbol.ToDisplayString(GlobalOpenTypeNameFormat),
         symbol.Name,
         order,
         requiredAttrMetadata,
         requiredIfaceMetadata,
         onlyWhenFailureFactory,
         requiresFailureFactory,
         requiresResultInspectable,
         honorAllowAnonymous,
         new SequenceArray<string>(pipelines),
         new SequenceArray<string>(excludedPipelines),
         isBuiltIn,
         stageLifetime));
   }

   private static AuthMetadataSpec ExtractStreamQueryMetadata(
      ITypeSymbol queryType,
      out string[] queryAttributeMetadataNames,
      out string[] queryInterfaceMetadataNames)
   {
      if (queryType is not INamedTypeSymbol named)
      {
         queryAttributeMetadataNames = [];
         queryInterfaceMetadataNames = [];
         return new AuthMetadataSpec(false, [], []);
      }

      var allowAnonymous = false;
      var auth = new AuthMetadataSpec(false, [], []);
      var attrs = named.GetAttributes();
      var attrList = new List<string>(attrs.Length);

      for (var i = 0; i < attrs.Length; i++)
      {
         var a = attrs[i];

         if (a.AttributeClass is null)
         {
            continue;
         }

         var meta = GetMetadataName(a.AttributeClass);
         attrList.Add(meta);

         if (string.Equals(meta, AllowAnonymousAttributeMetadata, StringComparison.Ordinal))
         {
            allowAnonymous = true;
         }
         else if (string.Equals(meta, AuthorizeAttributeMetadata, StringComparison.Ordinal))
         {
            auth = ExtractAuthMetadata(a);
         }
      }

      var allIfaces = named.AllInterfaces;
      var ifaceList = new List<string>(allIfaces.Length);

      for (var i = 0; i < allIfaces.Length; i++)
      {
         ifaceList.Add(GetMetadataName(allIfaces[i]));
      }

      queryAttributeMetadataNames = attrList.ToArray();
      queryInterfaceMetadataNames = ifaceList.ToArray();
      return allowAnonymous ? new AuthMetadataSpec(false, [], []) : auth;
   }

   private static bool IsUnsupportedStreamAttribute(string attrMeta, List<StageSpec> sortedStages)
   {
      if (string.Equals(attrMeta, AuthorizeAttributeMetadata, StringComparison.Ordinal)
         || string.Equals(attrMeta, AllowAnonymousAttributeMetadata, StringComparison.Ordinal))
      {
         return false;
      }

      for (var i = 0; i < UnsupportedStreamAttributeMetadataNames.Length; i++)
      {
         if (string.Equals(attrMeta, UnsupportedStreamAttributeMetadataNames[i], StringComparison.Ordinal))
         {
            return true;
         }
      }

      for (var i = 0; i < sortedStages.Count; i++)
      {
         var reqAttr = sortedStages[i].RequiredAttributeMetadataName;

         if (reqAttr is not null && string.Equals(attrMeta, reqAttr, StringComparison.Ordinal))
         {
            return true;
         }
      }

      return false;
   }

   private static bool IsUnsupportedStreamInterface(string ifaceMeta, List<StageSpec> sortedStages)
   {
      if (string.Equals(ifaceMeta, ValidatableInterfaceMetadata, StringComparison.Ordinal))
      {
         return true;
      }

      for (var i = 0; i < sortedStages.Count; i++)
      {
         var reqIface = sortedStages[i].RequiredInterfaceMetadataName;

         if (reqIface is not null && string.Equals(ifaceMeta, reqIface, StringComparison.Ordinal))
         {
            return true;
         }
      }

      return false;
   }

   private static string FormatControlDisplayName(string metadataName, bool isAttribute)
   {
      var lastDot = metadataName.LastIndexOf('.');
      var shortName = lastDot >= 0 ? metadataName.Substring(lastDot + 1) : metadataName;
      var backtick = shortName.IndexOf('`');

      if (backtick >= 0)
      {
         shortName = shortName.Substring(0, backtick);
      }

      if (isAttribute)
      {
         if (shortName.Length > 9 && shortName.EndsWith("Attribute", StringComparison.Ordinal))
         {
            shortName = shortName.Substring(0, shortName.Length - 9);
         }

         return "[" + shortName + "]";
      }

      return shortName;
   }

   private static HandlerLifetimeKind ExtractHandlerLifetime(INamedTypeSymbol symbol)
   {
      var attr = FindAttribute(symbol, PipelineHandlerAttributeMetadata);

      if (attr is not null && attr.ConstructorArguments.Length > 0 && attr.ConstructorArguments[0].Value is int raw)
      {
         return raw switch
         {
            0 => HandlerLifetimeKind.Singleton,
            2 => HandlerLifetimeKind.Transient,
            _ => HandlerLifetimeKind.Scoped
         };
      }

      return HandlerLifetimeKind.Scoped;
   }

   private static HandlerSpec BuildHandlerSpec(
      RequestKind kind,
      HandlerLifetimeKind lifetime,
      string handlerGlobal,
      ITypeSymbol requestType,
      ITypeSymbol responseType,
      LocationSpec? location)
   {
      var requestAttrs = new List<string>();
      var requestIfaces = new List<string>();
      var skippedStages = new List<string>();
      var pipelineName = "default";
      var isRawPipeline = false;
      var allowAnonymous = false;
      var auth = new AuthMetadataSpec(false, [], []);
      var rateLimit = new RateLimitMetadataSpec(false, string.Empty, 0, 0, true);
      var idempotency = new IdempotencyMetadataSpec(false, 300, false);
      var concurrencyLimit = new ConcurrencyLimitMetadataSpec(false, string.Empty, 1);
      var responseCache = new ResponseCacheMetadataSpec(false, 60, true, false);
      var varyByPrincipalExplicit = false;
      var retry = new RetryMetadataSpec(false, 1, 0);
      int? timeoutMs = null;

      if (requestType is INamedTypeSymbol reqNamed)
      {
         var attrs = reqNamed.GetAttributes();

         for (var i = 0; i < attrs.Length; i++)
         {
            var a = attrs[i];

            if (a.AttributeClass is null)
            {
               continue;
            }

            var meta = GetMetadataName(a.AttributeClass);
            requestAttrs.Add(meta);

            if (string.Equals(meta, AuthorizeAttributeMetadata, StringComparison.Ordinal))
            {
               auth = ExtractAuthMetadata(a);
            }
            else if (string.Equals(meta, AllowAnonymousAttributeMetadata, StringComparison.Ordinal))
            {
               allowAnonymous = true;
            }
            else if (string.Equals(meta, RawPipelineAttributeMetadata, StringComparison.Ordinal))
            {
               isRawPipeline = true;
            }
            else if (string.Equals(meta, PipelineAttributeMetadata, StringComparison.Ordinal))
            {
               var parsedName = ExtractFirstStringArg(a);

               if (!string.IsNullOrWhiteSpace(parsedName))
               {
                  pipelineName = parsedName!;
               }
            }
            else if (string.Equals(meta, SkipPipelineStageAttributeMetadata, StringComparison.Ordinal)
               && a.ConstructorArguments.Length > 0
               && a.ConstructorArguments[0].Value is INamedTypeSymbol skippedSymbol)
            {
               skippedStages.Add(skippedSymbol.ToDisplayString(GlobalOpenTypeNameFormat));
            }
            else if (string.Equals(meta, RateLimitAttributeMetadata, StringComparison.Ordinal))
            {
               rateLimit = ExtractRateLimitMetadata(a);
            }
            else if (string.Equals(meta, IdempotentAttributeMetadata, StringComparison.Ordinal))
            {
               idempotency = ExtractIdempotencyMetadata(a);
            }
            else if (string.Equals(meta, ConcurrencyLimitAttributeMetadata, StringComparison.Ordinal))
            {
               concurrencyLimit = ExtractConcurrencyLimitMetadata(a);
            }
            else if (string.Equals(meta, CacheResponseAttributeMetadata, StringComparison.Ordinal))
            {
               responseCache = ExtractResponseCacheMetadata(a, out varyByPrincipalExplicit);
            }
            else if (string.Equals(meta, RetryAttributeMetadata, StringComparison.Ordinal))
            {
               retry = ExtractRetryMetadata(a);
            }
            else if (string.Equals(meta, TimeoutAttributeMetadata, StringComparison.Ordinal)
               && a.ConstructorArguments.Length > 0
               && a.ConstructorArguments[0].Value is int ms)
            {
               timeoutMs = ms;
            }
         }

         var allIfaces = reqNamed.AllInterfaces;

         for (var i = 0; i < allIfaces.Length; i++)
         {
            requestIfaces.Add(GetMetadataName(allIfaces[i]));
         }

         if (responseCache.IsRequired)
         {
            if (auth.IsRequired && !allowAnonymous && !varyByPrincipalExplicit)
            {
               responseCache = responseCache with { VaryByPrincipal = true };
            }

            if (IsUnsafeCacheKeyType(reqNamed))
            {
               responseCache = responseCache with { HasUnsafeCacheKey = true };
            }
         }
      }

      var implementsFailureFactory = responseType is INamedTypeSymbol respNamed
         && ImplementsInterface(respNamed, FailureFactoryInterfaceMetadata);

      var implementsResultInspectable = responseType is INamedTypeSymbol respInspectNamed
         && ImplementsInterface(respInspectNamed, ResultInspectableInterfaceMetadata);

      var httpEndpoint = ExtractHttpEndpointSpec(requestType, responseType, isStreamQuery: false);

      return new HandlerSpec(
         kind,
         lifetime,
         IsPubliclyAccessible(requestType) && IsPubliclyAccessible(responseType),
         handlerGlobal,
         requestType.ToDisplayString(GlobalTypeFormat),
         requestType.Name,
         responseType.ToDisplayString(GlobalTypeFormat),
         responseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
         implementsFailureFactory,
         implementsResultInspectable,
         pipelineName,
         isRawPipeline,
         allowAnonymous,
         new SequenceArray<string>(skippedStages.ToArray()),
         new SequenceArray<string>(requestAttrs.ToArray()),
         new SequenceArray<string>(requestIfaces.ToArray()),
         auth,
         rateLimit,
         idempotency,
         concurrencyLimit,
         responseCache,
         retry,
         timeoutMs,
         httpEndpoint,
         location);
   }

   private static AuthMetadataSpec ExtractAuthMetadata(AttributeData attr)
   {
      var roles = Array.Empty<string>();
      var scopes = Array.Empty<string>();

      for (var i = 0; i < attr.NamedArguments.Length; i++)
      {
         var named = attr.NamedArguments[i];

         if (string.Equals(named.Key, "Roles", StringComparison.Ordinal))
         {
            roles = ExtractStringArray(named.Value);
         }
         else if (string.Equals(named.Key, "Scopes", StringComparison.Ordinal))
         {
            scopes = ExtractStringArray(named.Value);
         }
      }

      return new AuthMetadataSpec(
         true,
         new SequenceArray<string>(roles),
         new SequenceArray<string>(scopes));
   }

   private static RateLimitMetadataSpec ExtractRateLimitMetadata(AttributeData attr)
   {
      var bucket = "default";
      var permits = 60;
      var windowSeconds = 60;
      var partitionByPrincipal = true;

      if (attr.ConstructorArguments.Length >= 3)
      {
         if (attr.ConstructorArguments[0].Value is string b && !string.IsNullOrWhiteSpace(b))
         {
            bucket = b;
         }

         if (attr.ConstructorArguments[1].Value is int p)
         {
            permits = p;
         }

         if (attr.ConstructorArguments[2].Value is int w)
         {
            windowSeconds = w;
         }
      }

      for (var i = 0; i < attr.NamedArguments.Length; i++)
      {
         var named = attr.NamedArguments[i];

         if (string.Equals(named.Key, "PartitionByPrincipal", StringComparison.Ordinal)
            && named.Value.Value is bool flag)
         {
            partitionByPrincipal = flag;
         }
      }

      return new RateLimitMetadataSpec(true, bucket, permits, windowSeconds, partitionByPrincipal);
   }

   private static IdempotencyMetadataSpec ExtractIdempotencyMetadata(AttributeData attr)
   {
      var ttlSeconds = 300;
      var requireKey = false;
      var validatePayload = false;

      if (attr.ConstructorArguments.Length >= 1 && attr.ConstructorArguments[0].Value is int ttl)
      {
         ttlSeconds = ttl;
      }

      for (var i = 0; i < attr.NamedArguments.Length; i++)
      {
         var named = attr.NamedArguments[i];

         if (string.Equals(named.Key, "RequireKey", StringComparison.Ordinal)
            && named.Value.Value is bool flag)
         {
            requireKey = flag;
         }
         else if (string.Equals(named.Key, "ValidatePayload", StringComparison.Ordinal)
            && named.Value.Value is bool validateFlag)
         {
            validatePayload = validateFlag;
         }
      }

      return new IdempotencyMetadataSpec(true, ttlSeconds, requireKey, validatePayload);
   }

   private static ConcurrencyLimitMetadataSpec ExtractConcurrencyLimitMetadata(AttributeData attr)
   {
      var bucket = "default";
      var maxConcurrent = 1;

      if (attr.ConstructorArguments.Length >= 2)
      {
         if (attr.ConstructorArguments[0].Value is string b && !string.IsNullOrWhiteSpace(b))
         {
            bucket = b;
         }

         if (attr.ConstructorArguments[1].Value is int max)
         {
            maxConcurrent = max;
         }
      }

      return new ConcurrencyLimitMetadataSpec(true, bucket, maxConcurrent);
   }

   private static ResponseCacheMetadataSpec ExtractResponseCacheMetadata(AttributeData attr, out bool varyByPrincipalExplicit)
   {
      var ttlSeconds = 60;
      var varyByLanguage = true;
      var varyByPrincipal = false;
      varyByPrincipalExplicit = false;

      if (attr.ConstructorArguments.Length >= 1 && attr.ConstructorArguments[0].Value is int ttl)
      {
         ttlSeconds = ttl;
      }

      for (var i = 0; i < attr.NamedArguments.Length; i++)
      {
         var named = attr.NamedArguments[i];

         if (string.Equals(named.Key, "VaryByLanguage", StringComparison.Ordinal) && named.Value.Value is bool lang)
         {
            varyByLanguage = lang;
         }
         else if (string.Equals(named.Key, "VaryByPrincipal", StringComparison.Ordinal) && named.Value.Value is bool princ)
         {
            varyByPrincipal = princ;
            varyByPrincipalExplicit = true;
         }
      }

      return new ResponseCacheMetadataSpec(true, ttlSeconds, varyByLanguage, varyByPrincipal);
   }

   private static bool IsUnsafeCacheKeyType(INamedTypeSymbol reqNamed)
   {
      if (reqNamed.IsRecord || ImplementsInterface(reqNamed, CacheKeyableInterfaceMetadata))
      {
         return false;
      }

      if (reqNamed.TypeKind != TypeKind.Class && reqNamed.TypeKind != TypeKind.Struct)
      {
         return false;
      }

      if (OverridesObjectToString(reqNamed))
      {
         return false;
      }

      return HasInstanceState(reqNamed);
   }

   private static bool OverridesObjectToString(INamedTypeSymbol symbol)
   {
      for (var current = symbol;
         current is not null && current.SpecialType != SpecialType.System_Object && current.SpecialType != SpecialType.System_ValueType;
         current = current.BaseType)
      {
         var members = current.GetMembers("ToString");

         for (var i = 0; i < members.Length; i++)
         {
            if (members[i] is IMethodSymbol method
               && !method.IsStatic
               && method.IsOverride
               && method.Parameters.Length == 0
               && method.ReturnType.SpecialType == SpecialType.System_String)
            {
               return true;
            }
         }
      }

      return false;
   }

   private static bool HasInstanceState(INamedTypeSymbol symbol)
   {
      for (var current = symbol;
         current is not null && current.SpecialType != SpecialType.System_Object && current.SpecialType != SpecialType.System_ValueType;
         current = current.BaseType)
      {
         var members = current.GetMembers();

         for (var i = 0; i < members.Length; i++)
         {
            if (members[i] is IPropertySymbol prop && !prop.IsStatic)
            {
               return true;
            }

            if (members[i] is IFieldSymbol field && !field.IsStatic)
            {
               return true;
            }
         }
      }

      return false;
   }

   private static RetryMetadataSpec ExtractRetryMetadata(AttributeData attr)
   {
      var maxAttempts = 3;
      var baseDelayMs = 50;
      var maxJitterMs = -1;

      if (attr.ConstructorArguments.Length >= 1 && attr.ConstructorArguments[0].Value is int attempts)
      {
         maxAttempts = attempts;
      }

      if (attr.ConstructorArguments.Length >= 2 && attr.ConstructorArguments[1].Value is int delay)
      {
         baseDelayMs = delay;
      }

      for (var i = 0; i < attr.NamedArguments.Length; i++)
      {
         var named = attr.NamedArguments[i];

         if (string.Equals(named.Key, "MaxJitterMilliseconds", StringComparison.Ordinal)
            && named.Value.Value is int jitter)
         {
            maxJitterMs = jitter;
         }
      }

      return new RetryMetadataSpec(true, maxAttempts, baseDelayMs, maxJitterMs);
   }

   private static string[] ExtractStringArray(TypedConstant constant)
   {
      if (constant.Kind != TypedConstantKind.Array || constant.Values.IsDefaultOrEmpty)
      {
         return Array.Empty<string>();
      }

      var list = new List<string>(constant.Values.Length);

      for (var i = 0; i < constant.Values.Length; i++)
      {
         if (constant.Values[i].Value is string s && !string.IsNullOrWhiteSpace(s))
         {
            list.Add(s);
         }
      }

      return list.ToArray();
   }

   private static string? ExtractDistributedTopic(INamedTypeSymbol symbol)
   {
      var attr = FindAttribute(symbol, DistributedEventAttributeMetadata);
      return attr is null ? null : ExtractFirstStringArg(attr);
   }

   private static string? ExtractFirstStringArg(AttributeData attr)
      => attr.ConstructorArguments.Length > 0 && attr.ConstructorArguments[0].Value is string s
         ? s
         : null;

   private static AttributeData? FindAttribute(ISymbol symbol, string metadataName)
   {
      var attrs = symbol.GetAttributes();

      for (var i = 0; i < attrs.Length; i++)
      {
         if (HasMetadataName(attrs[i].AttributeClass, metadataName))
         {
            return attrs[i];
         }
      }

      return null;
   }

   private static bool ImplementsInterface(INamedTypeSymbol symbol, string metadataName)
   {
      var interfaces = symbol.AllInterfaces;

      for (var i = 0; i < interfaces.Length; i++)
      {
         if (HasMetadataName(interfaces[i], metadataName))
         {
            return true;
         }
      }

      return false;
   }

   private static HttpEndpointSpec ExtractHttpEndpointSpec(
      ITypeSymbol requestType,
      ITypeSymbol responseType,
      bool isStreamQuery)
   {
      if (requestType is not INamedTypeSymbol reqNamed)
      {
         return default;
      }

      var attr = FindAttribute(reqNamed, HttpEndpointAttributeMetadata);

      if (attr is null || attr.ConstructorArguments.Length < 2)
      {
         return default;
      }

      var rawMethod = attr.ConstructorArguments[0].Value as string;
      var rawRoute = attr.ConstructorArguments[1].Value as string;

      if (string.IsNullOrWhiteSpace(rawMethod) || string.IsNullOrWhiteSpace(rawRoute))
      {
         return default;
      }

      var method = rawMethod!.Trim().ToUpperInvariant();
      var route = rawRoute!.Trim();
      var successStatusCode = 0;
      byte bodyMode = 0;
      byte responseMode = 0;
      var sseEventName = "message";

      for (var i = 0; i < attr.NamedArguments.Length; i++)
      {
         var named = attr.NamedArguments[i];

         if (string.Equals(named.Key, "SuccessStatusCode", StringComparison.Ordinal)
            && named.Value.Value is int status)
         {
            successStatusCode = status;
         }
         else if (string.Equals(named.Key, "BodyMode", StringComparison.Ordinal)
            && named.Value.Value is not null)
         {
            bodyMode = Convert.ToByte(named.Value.Value, CultureInfo.InvariantCulture);
         }
         else if (string.Equals(named.Key, "ResponseMode", StringComparison.Ordinal)
            && named.Value.Value is not null)
         {
            responseMode = Convert.ToByte(named.Value.Value, CultureInfo.InvariantCulture);
         }
         else if (string.Equals(named.Key, "SseEventName", StringComparison.Ordinal)
            && named.Value.Value is string ev
            && !string.IsNullOrWhiteSpace(ev))
         {
            sseEventName = ev;
         }
      }

      var responseIsPipelineResult = false;
      var responseIsPipelineUnit = false;
      var responseInnerGlobal = responseType.ToDisplayString(GlobalTypeFormat);

      if (!isStreamQuery
         && responseType is INamedTypeSymbol respNamed
         && HasMetadataName(respNamed, PipelineResultMetadata)
         && respNamed.TypeArguments.Length == 1)
      {
         responseIsPipelineResult = true;
         var inner = respNamed.TypeArguments[0];
         responseInnerGlobal = inner.ToDisplayString(GlobalTypeFormat);
         responseIsPipelineUnit = inner is INamedTypeSymbol innerNamed
            && HasMetadataName(innerNamed, PipelineUnitMetadata);
      }

      var canUseWith = reqNamed.IsRecord || reqNamed.TypeKind == TypeKind.Struct;
      var parameters = ExtractHttpParameters(reqNamed, method, route, bodyMode);

      return new HttpEndpointSpec(
         true,
         method,
         route,
         successStatusCode,
         bodyMode,
         responseMode,
         sseEventName,
         responseIsPipelineResult,
         responseIsPipelineUnit,
         responseInnerGlobal,
         canUseWith,
         parameters);
   }

   private static SequenceArray<HttpParamSpec> ExtractHttpParameters(
      INamedTypeSymbol reqNamed,
      string method,
      string route,
      byte bodyMode)
   {
      var members = reqNamed.GetMembers();
      var properties = new List<IPropertySymbol>();
      var propByName = new Dictionary<string, IPropertySymbol>(StringComparer.OrdinalIgnoreCase);

      for (var i = 0; i < members.Length; i++)
      {
         if (members[i] is IPropertySymbol prop
            && !prop.IsStatic
            && !prop.IsIndexer
            && prop.DeclaredAccessibility == Accessibility.Public)
         {
            properties.Add(prop);
            propByName[prop.Name] = prop;
         }
      }

      var ctor = FindPrimaryConstructor(reqNamed);
      var result = new List<HttpParamSpec>();
      var coveredProperties = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      var isBodyVerb = string.Equals(method, "POST", StringComparison.Ordinal)
         || string.Equals(method, "PUT", StringComparison.Ordinal)
         || string.Equals(method, "PATCH", StringComparison.Ordinal);

      if (bodyMode == 0 && HasAnyExplicitFormParam(ctor, properties))
      {
         bodyMode = 4;
      }

      if (ctor is not null)
      {
         var ctorParams = ctor.Parameters;

         for (var i = 0; i < ctorParams.Length; i++)
         {
            var param = ctorParams[i];
            propByName.TryGetValue(param.Name, out var matchingProp);

            if (matchingProp is not null)
            {
               coveredProperties.Add(matchingProp.Name);
            }

            ClassifyScalarType(param.Type, out var scalarKind, out var typeGlobalName, out var isNullable);
            var propName = matchingProp?.Name ?? param.Name;
            var source = HttpParamSource.Body;
            var wireName = param.Name;

            if (TryExtractExplicitParamSource(param, matchingProp, out var explicitSource, out var explicitWire))
            {
               source = explicitSource;

               if (!string.IsNullOrWhiteSpace(explicitWire))
               {
                  wireName = explicitWire!;
               }
               else if (source == HttpParamSource.Route && TryFindRouteToken(route, param.Name, out var matchedToken))
               {
                  wireName = matchedToken;
               }
            }
            else if (TryFindRouteToken(route, param.Name, out var implicitRouteToken))
            {
               source = HttpParamSource.Route;
               wireName = implicitRouteToken;
            }
            else if (bodyMode == 4)
            {
               source = scalarKind != HttpScalarKind.Unsupported
                  ? HttpParamSource.Form
                  : HttpParamSource.Body;
            }
            else if (bodyMode == 1 || bodyMode == 3 || !isBodyVerb)
            {
               source = scalarKind != HttpScalarKind.Unsupported
                  ? HttpParamSource.Query
                  : HttpParamSource.Body;
            }

            var hasDefault = param.HasExplicitDefaultValue;
            var defaultLiteral = hasDefault
               ? FormatDefaultLiteral(param.ExplicitDefaultValue, scalarKind, typeGlobalName, isNullable)
               : (isNullable ? "null" : "default");

            result.Add(new HttpParamSpec(
               param.Name,
               propName,
               wireName,
               source,
               scalarKind,
               typeGlobalName,
               isNullable,
               hasDefault,
               defaultLiteral,
               IsConstructorParameter: true));
         }
      }

      for (var i = 0; i < properties.Count; i++)
      {
         var prop = properties[i];

         if (coveredProperties.Contains(prop.Name)
            || prop.SetMethod is null
            || prop.SetMethod.DeclaredAccessibility != Accessibility.Public)
         {
            continue;
         }

         ClassifyScalarType(prop.Type, out var scalarKind, out var typeGlobalName, out var isNullable);
         var hasExplicit = TryExtractExplicitParamSource(prop, null, out var source, out var explicitWire);
         var wireName = prop.Name;

         if (hasExplicit)
         {
            if (!string.IsNullOrWhiteSpace(explicitWire))
            {
               wireName = explicitWire!;
            }
            else if (source == HttpParamSource.Route && TryFindRouteToken(route, prop.Name, out var matchedToken))
            {
               wireName = matchedToken;
            }
         }
         else if (TryFindRouteToken(route, prop.Name, out var implicitRouteToken))
         {
            source = HttpParamSource.Route;
            wireName = implicitRouteToken;
         }
         else if (bodyMode == 4 && scalarKind != HttpScalarKind.Unsupported)
         {
            source = HttpParamSource.Form;
         }
         else if (isBodyVerb && bodyMode is 0 or 2)
         {
            source = HttpParamSource.Body;
         }
         else
         {
            continue;
         }

         var hasDefault = false;
         var defaultLiteral = isNullable ? "null" : "default";

         if (prop.DeclaringSyntaxReferences.Length > 0
            && prop.DeclaringSyntaxReferences[0].GetSyntax() is PropertyDeclarationSyntax { Initializer.Value: LiteralExpressionSyntax lit })
         {
            hasDefault = true;
            defaultLiteral = lit.Token.Text;
         }

         result.Add(new HttpParamSpec(
            prop.Name,
            prop.Name,
            wireName,
            source,
            scalarKind,
            typeGlobalName,
            isNullable,
            hasDefault,
            defaultLiteral,
            IsConstructorParameter: false));
      }

      return new SequenceArray<HttpParamSpec>(result.ToArray());
   }

   private static bool HasAnyExplicitFormParam(IMethodSymbol? ctor, List<IPropertySymbol> properties)
   {
      if (ctor is not null)
      {
         for (var i = 0; i < ctor.Parameters.Length; i++)
         {
            if (FindAttribute(ctor.Parameters[i], FromFormParamAttributeMetadata) is not null)
            {
               return true;
            }
         }
      }

      for (var i = 0; i < properties.Count; i++)
      {
         if (FindAttribute(properties[i], FromFormParamAttributeMetadata) is not null)
         {
            return true;
         }
      }

      return false;
   }

   private static IMethodSymbol? FindPrimaryConstructor(INamedTypeSymbol reqNamed)
   {
      IMethodSymbol? best = null;
      var ctors = reqNamed.InstanceConstructors;

      for (var i = 0; i < ctors.Length; i++)
      {
         var ctor = ctors[i];

         if (ctor.DeclaredAccessibility != Accessibility.Public)
         {
            continue;
         }

         if (ctor.Parameters.Length == 1
            && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, reqNamed))
         {
            continue;
         }

         if (best is null || ctor.Parameters.Length > best.Parameters.Length)
         {
            best = ctor;
         }
      }

      return best;
   }

   private static bool TryExtractExplicitParamSource(
      ISymbol primary,
      ISymbol? secondary,
      out HttpParamSource source,
      out string? explicitName)
   {
      if (TryExtractExplicitParamSourceFromSymbol(primary, out source, out explicitName))
      {
         return true;
      }

      if (secondary is not null
         && TryExtractExplicitParamSourceFromSymbol(secondary, out source, out explicitName))
      {
         return true;
      }

      source = HttpParamSource.Body;
      explicitName = null;
      return false;
   }

   private static bool TryExtractExplicitParamSourceFromSymbol(
      ISymbol symbol,
      out HttpParamSource source,
      out string? explicitName)
   {
      var attrs = symbol.GetAttributes();

      for (var i = 0; i < attrs.Length; i++)
      {
         var attr = attrs[i];

         if (attr.AttributeClass is null)
         {
            continue;
         }

         var meta = GetMetadataName(attr.AttributeClass);

         if (string.Equals(meta, FromRouteParamAttributeMetadata, StringComparison.Ordinal))
         {
            source = HttpParamSource.Route;
            explicitName = ExtractFirstStringArg(attr);
            return true;
         }

         if (string.Equals(meta, FromQueryParamAttributeMetadata, StringComparison.Ordinal))
         {
            source = HttpParamSource.Query;
            explicitName = ExtractFirstStringArg(attr);
            return true;
         }

         if (string.Equals(meta, FromHeaderParamAttributeMetadata, StringComparison.Ordinal))
         {
            source = HttpParamSource.Header;
            explicitName = ExtractFirstStringArg(attr);
            return true;
         }

         if (string.Equals(meta, FromCookieParamAttributeMetadata, StringComparison.Ordinal))
         {
            source = HttpParamSource.Cookie;
            explicitName = ExtractFirstStringArg(attr);
            return true;
         }

         if (string.Equals(meta, FromFormParamAttributeMetadata, StringComparison.Ordinal))
         {
            source = HttpParamSource.Form;
            explicitName = ExtractFirstStringArg(attr);
            return true;
         }
      }

      source = HttpParamSource.Body;
      explicitName = null;
      return false;
   }

   private static void ClassifyScalarType(
      ITypeSymbol type,
      out HttpScalarKind scalarKind,
      out string typeGlobalName,
      out bool isNullable)
   {
      isNullable = type.NullableAnnotation == NullableAnnotation.Annotated;
      var effective = type;

      if (type is INamedTypeSymbol named
         && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
         && named.TypeArguments.Length == 1)
      {
         isNullable = true;
         effective = named.TypeArguments[0];
      }

      typeGlobalName = effective.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(GlobalTypeFormat);

      if (effective.TypeKind == TypeKind.Enum)
      {
         scalarKind = HttpScalarKind.Enum;
         return;
      }

      scalarKind = effective.SpecialType switch
      {
         SpecialType.System_String => HttpScalarKind.String,
         SpecialType.System_Int32 => HttpScalarKind.Int32,
         SpecialType.System_Int64 => HttpScalarKind.Int64,
         SpecialType.System_Boolean => HttpScalarKind.Boolean,
         SpecialType.System_Double => HttpScalarKind.Double,
         SpecialType.System_Decimal => HttpScalarKind.Decimal,
         _ => effective is INamedTypeSymbol effectiveNamed
            ? GetMetadataName(effectiveNamed) switch
            {
               "System.Guid" => HttpScalarKind.Guid,
               "System.DateTimeOffset" => HttpScalarKind.DateTimeOffset,
               "System.DateOnly" => HttpScalarKind.DateOnly,
               "System.TimeOnly" => HttpScalarKind.TimeOnly,
               _ => HttpScalarKind.Unsupported
            }
            : HttpScalarKind.Unsupported
      };
   }

   private static string FormatDefaultLiteral(
      object? rawDefault,
      HttpScalarKind scalarKind,
      string typeGlobalName,
      bool isNullable)
   {
      if (rawDefault is null)
      {
         return isNullable || scalarKind == HttpScalarKind.String ? "null" : "default";
      }

      if (scalarKind == HttpScalarKind.Enum)
      {
         var numText = Convert.ToString(rawDefault, CultureInfo.InvariantCulture) ?? "0";
         return $"({typeGlobalName})({numText})";
      }

      if (rawDefault is string s)
      {
         return "\"" + EscapeString(s) + "\"";
      }

      if (rawDefault is bool b)
      {
         return b ? "true" : "false";
      }

      if (rawDefault is int i32)
      {
         return i32.ToString(CultureInfo.InvariantCulture);
      }

      if (rawDefault is long i64)
      {
         return i64.ToString(CultureInfo.InvariantCulture) + "L";
      }

      if (rawDefault is double d)
      {
         if (double.IsNaN(d))
         {
            return "double.NaN";
         }

         if (double.IsPositiveInfinity(d))
         {
            return "double.PositiveInfinity";
         }

         if (double.IsNegativeInfinity(d))
         {
            return "double.NegativeInfinity";
         }

         return d.ToString("R", CultureInfo.InvariantCulture) + "d";
      }

      if (rawDefault is decimal m)
      {
         return m.ToString(CultureInfo.InvariantCulture) + "m";
      }

      return "default";
   }

   private static bool TryFindRouteToken(string route, string memberName, out string tokenName)
   {
      var index = 0;

      while (index < route.Length)
      {
         var open = route.IndexOf('{', index);

         if (open < 0)
         {
            break;
         }

         var close = route.IndexOf('}', open + 1);

         if (close < 0)
         {
            break;
         }

         var rawToken = route.Substring(open + 1, close - open - 1).Trim();
         var colon = rawToken.IndexOf(':');

         if (colon >= 0)
         {
            rawToken = rawToken.Substring(0, colon);
         }

         if (rawToken.StartsWith("*", StringComparison.Ordinal))
         {
            rawToken = rawToken.Substring(1);
         }

         if (rawToken.EndsWith("?", StringComparison.Ordinal))
         {
            rawToken = rawToken.Substring(0, rawToken.Length - 1);
         }

         if (string.Equals(rawToken, memberName, StringComparison.OrdinalIgnoreCase))
         {
            tokenName = rawToken;
            return true;
         }

         index = close + 1;
      }

      tokenName = string.Empty;
      return false;
   }

   private static string? ExtractAssemblyModuleName(Compilation compilation)
   {
      var attrs = compilation.Assembly.GetAttributes();

      for (var i = 0; i < attrs.Length; i++)
      {
         var attr = attrs[i];

         if (attr.AttributeClass is not null && HasMetadataName(attr.AttributeClass, PipelineModuleAttributeMetadata))
         {
            var raw = ExtractFirstStringArg(attr);

            if (!string.IsNullOrWhiteSpace(raw))
            {
               return raw;
            }
         }
      }

      return null;
   }

   private static bool TrySanitizeAssemblyIdentifier(string? assemblyName, out string identifier)
   {
      if (string.IsNullOrWhiteSpace(assemblyName))
      {
         identifier = string.Empty;
         return false;
      }

      var source = assemblyName!;
      var buffer = new char[source.Length + 1];
      var pos = 0;
      var capitalizeNext = true;

      for (var i = 0; i < source.Length; i++)
      {
         var c = source[i];

         if (char.IsLetterOrDigit(c))
         {
            if (pos == 0 && char.IsDigit(c))
            {
               buffer[pos++] = '_';
            }

            buffer[pos++] = capitalizeNext ? char.ToUpperInvariant(c) : c;
            capitalizeNext = false;
         }
         else
         {
            capitalizeNext = true;
         }
      }

      if (pos == 0)
      {
         identifier = string.Empty;
         return false;
      }

      identifier = new string(buffer, 0, pos);
      return true;
   }

   private static bool IsPubliclyAccessible(ITypeSymbol type)
   {
      if (type is IArrayTypeSymbol arrayType)
      {
         return IsPubliclyAccessible(arrayType.ElementType);
      }

      if (type is IPointerTypeSymbol or IFunctionPointerTypeSymbol)
      {
         return false;
      }

      if (type is ITypeParameterSymbol)
      {
         return true;
      }

      if (type is not INamedTypeSymbol named)
      {
         return type.SpecialType != SpecialType.None;
      }

      for (var current = named; current is not null; current = current.ContainingType)
      {
         if (current.DeclaredAccessibility != Accessibility.Public)
         {
            return false;
         }
      }

      var args = named.TypeArguments;

      for (var i = 0; i < args.Length; i++)
      {
         if (!IsPubliclyAccessible(args[i]))
         {
            return false;
         }
      }

      return true;
   }
}
