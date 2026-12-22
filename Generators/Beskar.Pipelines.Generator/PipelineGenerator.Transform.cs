using System.Collections.Immutable;
using System.Globalization;
using Beskar.Pipelines.Generator.Helpers.Diagnostics;
using Beskar.Pipelines.Generator.Helpers.Memory;
using Beskar.Pipelines.Generator.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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

      var compilation = context.SemanticModel.Compilation;
      var currentAssembly = compilation.Assembly;
      var typeLocation = LocationSpec.FromLocation(typeDecl.Identifier.GetLocation());

      var handlers = new List<HandlerSpec>();
      var streamHandlers = new List<StreamHandlerSpec>();
      var eventHandlers = new List<EventHandlerSpec>();
      var distributedEvents = new List<DistributedEventSpec>();
      var stages = new List<StageSpec>();
      var locations = new List<CandidateLocationSpec>();
      var diagnostics = new List<DiagnosticSpec>();

      var stageAttr = FindAttribute(symbol, PipelineStageAttributeMetadata);

      if (stageAttr is not null)
      {
         TryExtractStage(symbol, stageAttr, isBuiltIn: false, currentAssembly, typeLocation, stages, diagnostics);
      }

      var distAttr = FindAttribute(symbol, DistributedEventAttributeMetadata);

      if (distAttr is not null
         && !symbol.IsGenericType
         && !ContainsErrorType(symbol)
         && IsAccessibleFromCurrentAssembly(symbol, currentAssembly)
         && ImplementsInterface(symbol, EventInterfaceMetadata))
      {
         var topic = ExtractFirstStringArg(distAttr);

         if (!string.IsNullOrWhiteSpace(topic))
         {
            distributedEvents.Add(new DistributedEventSpec(
               symbol.ToDisplayString(GlobalTypeFormat),
               topic!));
         }
      }

      if (symbol.TypeKind is TypeKind.Class or TypeKind.Struct)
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
            if (symbol.TypeKind != TypeKind.Class
               || symbol.IsAbstract
               || symbol.IsGenericType
               || !IsAccessibleFromCurrentAssembly(symbol, currentAssembly))
            {
               diagnostics.Add(new DiagnosticSpec(
                  InvalidHandlerDeclarationRule.Id,
                  [symbol.Name],
                  typeLocation));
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
                     var reqType = iface.TypeArguments[0];
                     var respType = iface.TypeArguments[1];

                     if (ContainsErrorType(reqType) || ContainsErrorType(respType))
                     {
                        continue;
                     }

                     if (!IsAccessibleFromCurrentAssembly(reqType, currentAssembly)
                        || !IsAccessibleFromCurrentAssembly(respType, currentAssembly))
                     {
                        diagnostics.Add(new DiagnosticSpec(
                           InvalidHandlerDeclarationRule.Id,
                           [symbol.Name],
                           typeLocation));
                        continue;
                     }

                     var spec = BuildHandlerSpec(
                        RequestKind.Command,
                        lifetime,
                        handlerGlobal,
                        reqType,
                        respType,
                        compilation,
                        typeLocation,
                        diagnostics);

                     handlers.Add(spec);
                     locations.Add(new CandidateLocationSpec(
                        MakeHandlerLocationKey(spec.RequestTypeGlobalName, spec.HandlerTypeGlobalName, spec.Kind),
                        typeLocation));
                  }
                  else if (HasMetadataName(iface, QueryHandlerInterfaceMetadata) && iface.TypeArguments.Length == 2)
                  {
                     var reqType = iface.TypeArguments[0];
                     var respType = iface.TypeArguments[1];

                     if (ContainsErrorType(reqType) || ContainsErrorType(respType))
                     {
                        continue;
                     }

                     if (!IsAccessibleFromCurrentAssembly(reqType, currentAssembly)
                        || !IsAccessibleFromCurrentAssembly(respType, currentAssembly))
                     {
                        diagnostics.Add(new DiagnosticSpec(
                           InvalidHandlerDeclarationRule.Id,
                           [symbol.Name],
                           typeLocation));
                        continue;
                     }

                     var spec = BuildHandlerSpec(
                        RequestKind.Query,
                        lifetime,
                        handlerGlobal,
                        reqType,
                        respType,
                        compilation,
                        typeLocation,
                        diagnostics);

                     handlers.Add(spec);
                     locations.Add(new CandidateLocationSpec(
                        MakeHandlerLocationKey(spec.RequestTypeGlobalName, spec.HandlerTypeGlobalName, spec.Kind),
                        typeLocation));
                  }
                  else if (HasMetadataName(iface, StreamQueryHandlerInterfaceMetadata) && iface.TypeArguments.Length == 2)
                  {
                     var queryType = iface.TypeArguments[0];
                     var itemType = iface.TypeArguments[1];

                     if (ContainsErrorType(queryType) || ContainsErrorType(itemType))
                     {
                        continue;
                     }

                     if (!IsAccessibleFromCurrentAssembly(queryType, currentAssembly)
                        || !IsAccessibleFromCurrentAssembly(itemType, currentAssembly))
                     {
                        diagnostics.Add(new DiagnosticSpec(
                           InvalidHandlerDeclarationRule.Id,
                           [symbol.Name],
                           typeLocation));
                        continue;
                     }

                     var streamAuth = ExtractStreamQueryMetadata(queryType, out var queryAttrs, out var queryIfaces);
                     var httpEndpoint = ExtractHttpEndpointSpec(
                        queryType,
                        itemType,
                        isStreamQuery: true,
                        compilation,
                        typeLocation,
                        diagnostics,
                        out var hasInvalidHttpBinding);

                     var queryGlobal = queryType.ToDisplayString(GlobalTypeFormat);

                     streamHandlers.Add(new StreamHandlerSpec(
                        lifetime,
                        IsPubliclyAccessible(queryType) && IsPubliclyAccessible(itemType),
                        handlerGlobal,
                        queryGlobal,
                        queryType.Name,
                        itemType.ToDisplayString(GlobalTypeFormat),
                        new SequenceArray<string>(queryAttrs),
                        new SequenceArray<string>(queryIfaces),
                        streamAuth,
                        httpEndpoint,
                        hasInvalidHttpBinding));

                     locations.Add(new CandidateLocationSpec(
                        MakeStreamLocationKey(queryGlobal, handlerGlobal),
                        typeLocation));
                  }
                  else if (HasMetadataName(iface, EventHandlerInterfaceMetadata) && iface.TypeArguments.Length == 1)
                  {
                     var eventType = iface.TypeArguments[0];

                     if (ContainsErrorType(eventType))
                     {
                        continue;
                     }

                     if (!IsAccessibleFromCurrentAssembly(eventType, currentAssembly))
                     {
                        diagnostics.Add(new DiagnosticSpec(
                           InvalidHandlerDeclarationRule.Id,
                           [symbol.Name],
                           typeLocation));
                        continue;
                     }

                     var eventTopic = eventType is INamedTypeSymbol eventNamed
                        ? ExtractDistributedTopic(eventNamed)
                        : null;

                     eventHandlers.Add(new EventHandlerSpec(
                        eventType.ToDisplayString(GlobalTypeFormat),
                        handlerGlobal,
                        lifetime,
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

      var code = new DiscoveredCodeSpec(
         new SequenceArray<HandlerSpec>(handlers.ToArray()),
         new SequenceArray<StreamHandlerSpec>(streamHandlers.ToArray()),
         new SequenceArray<EventHandlerSpec>(eventHandlers.ToArray()),
         new SequenceArray<DistributedEventSpec>(distributedEvents.ToArray()),
         new SequenceArray<StageSpec>(stages.ToArray()));

      return new DiscoveredItemSpec(
         code,
         new SequenceArray<CandidateLocationSpec>(locations.ToArray()),
         new SequenceArray<DiagnosticSpec>(diagnostics.ToArray()));
   }

   private static CompilationInfoSpec DiscoverCompilationInfo(Compilation compilation, CancellationToken ct)
   {
      var moduleOverride = ExtractAssemblyModuleName(compilation);
      var assemblyIdentifier = TrySanitizeAssemblyIdentifier(moduleOverride, out var overrideId)
         ? overrideId
         : (TrySanitizeAssemblyIdentifier(compilation.AssemblyName, out var asmId) ? asmId : "Assembly");

      var hasAspNetCoreAdapter = compilation.GetTypeByMetadataName(AspNetBindingHelperMetadata) is not null;
      var externalStages = new List<StageSpec>(KnownStageMetadataNames.Length);
      var referencedDistributedEvents = new List<DistributedEventSpec>();
      var ignoredExternalDiagnostics = new List<DiagnosticSpec>();
      var localDiagnostics = new List<DiagnosticSpec>();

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

         TryExtractStage(symbol, attr, isBuiltIn: true, compilation.Assembly, null, externalStages, ignoredExternalDiagnostics);
      }

      ValidateAndDiscoverLocalExportedStages(compilation, externalStages, localDiagnostics, ct);

      var referencedAssemblies = new List<IAssemblySymbol>();

      foreach (var referencedAssembly in compilation.SourceModule.ReferencedAssemblySymbols)
      {
         referencedAssemblies.Add(referencedAssembly);
      }

      referencedAssemblies.Sort(static (a, b) => string.CompareOrdinal(a.Identity.Name, b.Identity.Name));

      var hasOutgoingInternalsVisibleTo = HasInternalsVisibleToAttribute(compilation.Assembly);
      var hasIncomingFriendAssembly = false;

      for (var i = 0; i < referencedAssemblies.Count; i++)
      {
         ct.ThrowIfCancellationRequested();
         var refAssembly = referencedAssemblies[i];
         DiscoverReferencedExportedStages(compilation, refAssembly, externalStages, ignoredExternalDiagnostics, ct);
         DiscoverReferencedDistributedEvents(compilation, refAssembly, referencedDistributedEvents, ct);

         if (refAssembly.GivesAccessTo(compilation.Assembly))
         {
            hasIncomingFriendAssembly = true;
         }
      }

      var useGenericConvenienceAlias = hasOutgoingInternalsVisibleTo && !hasIncomingFriendAssembly;

      var codeInfo = new CompilationCodeInfoSpec(
         assemblyIdentifier,
         hasAspNetCoreAdapter,
         useGenericConvenienceAlias,
         new SequenceArray<StageSpec>(externalStages.ToArray()),
         new SequenceArray<DistributedEventSpec>(referencedDistributedEvents.ToArray()));

      return new CompilationInfoSpec(codeInfo, new SequenceArray<DiagnosticSpec>(localDiagnostics.ToArray()));
   }

   private static void DiscoverReferencedDistributedEvents(
      Compilation compilation,
      IAssemblySymbol assembly,
      List<DistributedEventSpec> distributedEvents,
      CancellationToken ct)
   {
      if (string.Equals(assembly.Identity.Name, ContractsAssemblySimpleName, StringComparison.Ordinal)
         || string.Equals(assembly.Identity.Name, "Beskar.Pipelines", StringComparison.Ordinal)
         || !ReferencesContractsAssembly(assembly))
      {
         return;
      }

      var stack = new Stack<INamespaceOrTypeSymbol>();
      stack.Push(assembly.GlobalNamespace);

      while (stack.Count > 0)
      {
         ct.ThrowIfCancellationRequested();
         var current = stack.Pop();

         if (current is INamespaceSymbol ns)
         {
            var subNamespaces = ns.GetNamespaceMembers();

            foreach (var childNs in subNamespaces)
            {
               stack.Push(childNs);
            }

            var types = ns.GetTypeMembers();

            for (var i = 0; i < types.Length; i++)
            {
               stack.Push(types[i]);
            }
         }
         else if (current is INamedTypeSymbol type)
         {
            var nested = type.GetTypeMembers();

            for (var i = 0; i < nested.Length; i++)
            {
               stack.Push(nested[i]);
            }

            if (type.IsGenericType
               || ContainsErrorType(type)
               || !IsAccessibleFromCurrentAssembly(type, compilation.Assembly))
            {
               continue;
            }

            var distAttr = FindAttribute(type, DistributedEventAttributeMetadata);

            if (distAttr is not null && ImplementsInterface(type, EventInterfaceMetadata))
            {
               var topic = ExtractFirstStringArg(distAttr);

               if (!string.IsNullOrWhiteSpace(topic))
               {
                  distributedEvents.Add(new DistributedEventSpec(
                     type.ToDisplayString(GlobalTypeFormat),
                     topic!));
               }
            }
         }
      }
   }

   private static bool ReferencesContractsAssembly(IAssemblySymbol assembly)
   {
      foreach (var module in assembly.Modules)
      {
         foreach (var referenced in module.ReferencedAssemblySymbols)
         {
            if (string.Equals(referenced.Identity.Name, ContractsAssemblySimpleName, StringComparison.Ordinal))
            {
               return true;
            }
         }
      }

      return false;
   }

   private static bool HasInternalsVisibleToAttribute(IAssemblySymbol assembly)
   {
      var attrs = assembly.GetAttributes();

      for (var i = 0; i < attrs.Length; i++)
      {
         var cls = attrs[i].AttributeClass;

         if (cls is not null && HasMetadataName(cls, InternalsVisibleToAttributeMetadata))
         {
            return true;
         }
      }

      return false;
   }

   private static void ValidateAndDiscoverLocalExportedStages(
      Compilation compilation,
      List<StageSpec> externalStages,
      List<DiagnosticSpec> diagnostics,
      CancellationToken ct)
   {
      var attrs = compilation.Assembly.GetAttributes();

      for (var i = 0; i < attrs.Length; i++)
      {
         ct.ThrowIfCancellationRequested();
         var attr = attrs[i];

         if (attr.AttributeClass is null
            || !HasMetadataName(attr.AttributeClass, ExportPipelineStageAttributeMetadata))
         {
            continue;
         }

         var attrLocation = attr.ApplicationSyntaxReference is { } syntaxRef
            ? LocationSpec.FromLocation(syntaxRef.GetSyntax(ct).GetLocation())
            : null;

         if (attr.ConstructorArguments.Length == 0
            || attr.ConstructorArguments[0].Value is not INamedTypeSymbol rawStageSymbol)
         {
            diagnostics.Add(new DiagnosticSpec(
               InvalidStageDeclarationRule.Id,
               ["ExportPipelineStage"],
               attrLocation));
            continue;
         }

         var stageSymbol = rawStageSymbol.IsUnboundGenericType
            ? rawStageSymbol.OriginalDefinition
            : rawStageSymbol;

         if (ContainsErrorType(stageSymbol))
         {
            continue;
         }

         var stageAttr = FindAttribute(stageSymbol, PipelineStageAttributeMetadata);

         if (stageAttr is null || !IsPubliclyAccessible(stageSymbol))
         {
            diagnostics.Add(new DiagnosticSpec(
               InvalidStageDeclarationRule.Id,
               [stageSymbol.Name],
               attrLocation));
            continue;
         }

         var isLocalStage = SymbolEqualityComparer.Default.Equals(stageSymbol.ContainingAssembly, compilation.Assembly);

         if (isLocalStage)
         {
            var probeStages = new List<StageSpec>(1);
            TryExtractStage(stageSymbol, stageAttr, isBuiltIn: false, compilation.Assembly, attrLocation, probeStages, diagnostics);
         }
         else
         {
            TryExtractStage(stageSymbol, stageAttr, isBuiltIn: false, compilation.Assembly, attrLocation, externalStages, diagnostics);
         }
      }
   }

   private static void DiscoverReferencedExportedStages(
      Compilation compilation,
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

         if (ContainsErrorType(stageSymbol)
            || !compilation.IsSymbolAccessibleWithin(stageSymbol, compilation.Assembly)
            || !IsAccessibleFromCurrentAssembly(stageSymbol, compilation.Assembly))
         {
            continue;
         }

         var stageAttr = FindAttribute(stageSymbol, PipelineStageAttributeMetadata);

         if (stageAttr is null)
         {
            continue;
         }

         TryExtractStage(stageSymbol, stageAttr, isBuiltIn: false, compilation.Assembly, null, stages, ignoredDiagnostics);
      }
   }

   private static PipelineAssemblySpec? BuildAssemblySpec(
      ImmutableArray<DiscoveredCodeSpec> discovered,
      CompilationCodeInfoSpec compilationInfo,
      CancellationToken ct)
   {
      CollectMergedItems(
         discovered,
         compilationInfo.ExternalStages,
         compilationInfo.ReferencedDistributedEvents,
         out var allHandlers,
         out var allStreamHandlers,
         out var allEventHandlers,
         out var allDistributedEvents,
         out var sortedStages,
         out var customStages,
         out var hasLocalCustomStages,
         ct);

      var validHandlers = new List<HandlerSpec>(allHandlers.Count);
      var seenRequests = new Dictionary<string, HandlerSpec>(StringComparer.Ordinal);

      for (var i = 0; i < allHandlers.Count; i++)
      {
         ct.ThrowIfCancellationRequested();
         var h = allHandlers[i];

         if (seenRequests.TryGetValue(h.RequestTypeGlobalName, out var existing))
         {
            continue;
         }

         seenRequests[h.RequestTypeGlobalName] = h;

         if (h.HasInvalidHttpBinding)
         {
            continue;
         }

         var stageMismatch = false;

         for (var s = 0; s < sortedStages.Count; s++)
         {
            var st = sortedStages[s];

            if (!StageAppliesTo(in st, in h))
            {
               continue;
            }

            if (!HandlerSatisfiesStageConstraints(in st, in h))
            {
               stageMismatch = true;
               break;
            }
         }

         if (h.ResponseCache.IsRequired
            && h.ResponseCache.HasUnsafeCacheKey
            && !IsStageExplicitlySkipped(in h, "global::Beskar.Pipelines.Stages.ResponseCacheStage"))
         {
            stageMismatch = true;
         }

         if (!stageMismatch)
         {
            validHandlers.Add(h);
         }
      }

      var validStreamHandlers = new List<StreamHandlerSpec>(allStreamHandlers.Count);
      var seenStreams = new Dictionary<string, StreamHandlerSpec>(StringComparer.Ordinal);

      for (var i = 0; i < allStreamHandlers.Count; i++)
      {
         ct.ThrowIfCancellationRequested();
         var sh = allStreamHandlers[i];

         if (seenStreams.ContainsKey(sh.QueryTypeGlobalName))
         {
            continue;
         }

         seenStreams[sh.QueryTypeGlobalName] = sh;

         if (sh.HasInvalidHttpBinding || HasAnyUnsupportedStreamControl(in sh, sortedStages))
         {
            continue;
         }

         validStreamHandlers.Add(sh);
      }

      var eventGroupMap = new Dictionary<string, (string? Topic, Dictionary<string, HandlerLifetimeKind> Handlers)>(StringComparer.Ordinal);

      for (var i = 0; i < allDistributedEvents.Count; i++)
      {
         var de = allDistributedEvents[i];

         if (!eventGroupMap.TryGetValue(de.EventTypeGlobalName, out var entry))
         {
            eventGroupMap[de.EventTypeGlobalName] = (de.Topic, new Dictionary<string, HandlerLifetimeKind>(StringComparer.Ordinal));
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
            entry = (eh.DistributedTopic, new Dictionary<string, HandlerLifetimeKind>(StringComparer.Ordinal));
            eventGroupMap[eh.EventTypeGlobalName] = entry;
         }
         else if (entry.Topic is null && eh.DistributedTopic is not null)
         {
            entry = (eh.DistributedTopic, entry.Handlers);
            eventGroupMap[eh.EventTypeGlobalName] = entry;
         }

         if (!entry.Handlers.ContainsKey(eh.HandlerTypeGlobalName))
         {
            entry.Handlers[eh.HandlerTypeGlobalName] = eh.Lifetime;
         }
      }

      var eventGroups = new List<EventGroupSpec>(eventGroupMap.Count);

      foreach (var pair in eventGroupMap)
      {
         var registrations = new List<EventHandlerRegistrationSpec>(pair.Value.Handlers.Count);

         foreach (var handlerPair in pair.Value.Handlers)
         {
            registrations.Add(new EventHandlerRegistrationSpec(handlerPair.Key, handlerPair.Value));
         }

         registrations.Sort(static (a, b) => string.CompareOrdinal(a.HandlerTypeGlobalName, b.HandlerTypeGlobalName));
         eventGroups.Add(new EventGroupSpec(
            pair.Key,
            pair.Value.Topic,
            new SequenceArray<EventHandlerRegistrationSpec>(registrations.ToArray())));
      }

      eventGroups.Sort(static (a, b) => string.CompareOrdinal(a.EventTypeGlobalName, b.EventTypeGlobalName));
      customStages.Sort(static (a, b) => string.CompareOrdinal(a.OpenTypeGlobalName, b.OpenTypeGlobalName));

      if (validHandlers.Count == 0
         && validStreamHandlers.Count == 0
         && eventGroups.Count == 0
         && !hasLocalCustomStages)
      {
         return null;
      }

      return new PipelineAssemblySpec(
         compilationInfo.AssemblyIdentifier,
         compilationInfo.HasAspNetCoreAdapter,
         compilationInfo.UseGenericConvenienceAlias,
         new SequenceArray<HandlerSpec>(validHandlers.ToArray()),
         new SequenceArray<StreamHandlerSpec>(validStreamHandlers.ToArray()),
         new SequenceArray<EventGroupSpec>(eventGroups.ToArray()),
         new SequenceArray<StageSpec>(sortedStages.ToArray()),
         new SequenceArray<CustomStageSpec>(customStages.ToArray()));
   }

   private static SequenceArray<DiagnosticSpec> BuildDiagnostics(
      ImmutableArray<DiscoveredItemSpec> discovered,
      CompilationInfoSpec compilationInfo,
      CancellationToken ct)
   {
      var codeItems = ImmutableArray.CreateBuilder<DiscoveredCodeSpec>(discovered.Length);
      var locationMap = new Dictionary<string, LocationSpec?>(StringComparer.Ordinal);
      var rawDiagnostics = new List<DiagnosticSpec>();

      var compDiags = compilationInfo.Diagnostics.Array;

      for (var i = 0; i < compDiags.Length; i++)
      {
         rawDiagnostics.Add(compDiags[i]);
      }

      for (var i = 0; i < discovered.Length; i++)
      {
         ct.ThrowIfCancellationRequested();
         var item = discovered[i];
         codeItems.Add(item.Code);

         var locs = item.Locations.Array;

         for (var j = 0; j < locs.Length; j++)
         {
            var loc = locs[j];

            if (!locationMap.ContainsKey(loc.Key))
            {
               locationMap[loc.Key] = loc.Location;
            }
         }

         var itemDiags = item.Diagnostics.Array;

         for (var j = 0; j < itemDiags.Length; j++)
         {
            rawDiagnostics.Add(itemDiags[j]);
         }
      }

      CollectMergedItems(
         codeItems.MoveToImmutable(),
         compilationInfo.Code.ExternalStages,
         compilationInfo.Code.ReferencedDistributedEvents,
         out var allHandlers,
         out var allStreamHandlers,
         out _,
         out _,
         out var sortedStages,
         out _,
         out _,
         ct);

      var seenRequests = new Dictionary<string, HandlerSpec>(StringComparer.Ordinal);

      for (var i = 0; i < allHandlers.Count; i++)
      {
         ct.ThrowIfCancellationRequested();
         var h = allHandlers[i];
         locationMap.TryGetValue(
            MakeHandlerLocationKey(h.RequestTypeGlobalName, h.HandlerTypeGlobalName, h.Kind),
            out var location);

         if (seenRequests.TryGetValue(h.RequestTypeGlobalName, out var existing))
         {
            if (string.Equals(existing.HandlerTypeGlobalName, h.HandlerTypeGlobalName, StringComparison.Ordinal)
               && existing.Kind == h.Kind)
            {
               continue;
            }

            rawDiagnostics.Add(new DiagnosticSpec(
               DuplicateHandlerRule.Id,
               [h.RequestDisplayName, existing.HandlerTypeGlobalName, h.HandlerTypeGlobalName],
               location,
               $"{DuplicateHandlerRule.Id}|{h.RequestTypeGlobalName}|{existing.HandlerTypeGlobalName}|{h.HandlerTypeGlobalName}"));
            continue;
         }

         seenRequests[h.RequestTypeGlobalName] = h;

         for (var s = 0; s < sortedStages.Count; s++)
         {
            var st = sortedStages[s];

            if (!StageAppliesTo(in st, in h))
            {
               continue;
            }

            if (!HandlerSatisfiesStageConstraints(in st, in h))
            {
               var requestFailed = !SatisfiesTypeConstraints(h.RequestTraits, st.RequestConstraints);
               var failingType = requestFailed ? h.RequestDisplayName : h.ResponseDisplayName;
               rawDiagnostics.Add(new DiagnosticSpec(
                  MissingResponseContractRule.Id,
                  [h.RequestDisplayName, st.DisplayName, failingType],
                  location,
                  $"{MissingResponseContractRule.Id}|{h.RequestTypeGlobalName}|{st.OpenTypeGlobalName}|{h.ResponseTypeGlobalName}"));
            }
         }

         if (h.ResponseCache.IsRequired
            && h.ResponseCache.HasUnsafeCacheKey
            && !IsStageExplicitlySkipped(in h, "global::Beskar.Pipelines.Stages.ResponseCacheStage"))
         {
            rawDiagnostics.Add(new DiagnosticSpec(
               UnsafeResponseCacheKeyRule.Id,
               [h.RequestDisplayName],
               location,
               $"{UnsafeResponseCacheKeyRule.Id}|{h.RequestTypeGlobalName}"));
         }
      }

      var seenStreams = new Dictionary<string, StreamHandlerSpec>(StringComparer.Ordinal);

      for (var i = 0; i < allStreamHandlers.Count; i++)
      {
         ct.ThrowIfCancellationRequested();
         var sh = allStreamHandlers[i];
         locationMap.TryGetValue(
            MakeStreamLocationKey(sh.QueryTypeGlobalName, sh.HandlerTypeGlobalName),
            out var location);

         if (seenStreams.TryGetValue(sh.QueryTypeGlobalName, out var existing))
         {
            if (string.Equals(existing.HandlerTypeGlobalName, sh.HandlerTypeGlobalName, StringComparison.Ordinal))
            {
               continue;
            }

            rawDiagnostics.Add(new DiagnosticSpec(
               DuplicateHandlerRule.Id,
               [sh.QueryDisplayName, existing.HandlerTypeGlobalName, sh.HandlerTypeGlobalName],
               location,
               $"{DuplicateHandlerRule.Id}|{sh.QueryTypeGlobalName}|{existing.HandlerTypeGlobalName}|{sh.HandlerTypeGlobalName}"));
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
               rawDiagnostics.Add(new DiagnosticSpec(
                  UnsupportedStreamControlRule.Id,
                  [sh.QueryDisplayName, FormatControlDisplayName(attrMeta, isAttribute: true)],
                  location,
                  $"{UnsupportedStreamControlRule.Id}|{sh.QueryTypeGlobalName}|{attrMeta}"));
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
               rawDiagnostics.Add(new DiagnosticSpec(
                  UnsupportedStreamControlRule.Id,
                  [sh.QueryDisplayName, FormatControlDisplayName(ifaceMeta, isAttribute: false)],
                  location,
                  $"{UnsupportedStreamControlRule.Id}|{sh.QueryTypeGlobalName}|{ifaceMeta}"));
            }
         }
      }

      if (rawDiagnostics.Count == 0)
      {
         return [];
      }

      rawDiagnostics.Sort(CompareDiagnosticSpecs);

      var deduped = new List<DiagnosticSpec>(rawDiagnostics.Count);
      var seenDiags = new HashSet<string>(StringComparer.Ordinal);

      for (var i = 0; i < rawDiagnostics.Count; i++)
      {
         var d = rawDiagnostics[i];
         var key = d.DeduplicationKey ?? (d.DiagnosticId + "|" + string.Join("|", d.Arguments.Array));

         if (seenDiags.Add(key))
         {
            deduped.Add(d);
         }
      }

      return new SequenceArray<DiagnosticSpec>(deduped.ToArray());
   }

   private static bool IsStageExplicitlySkipped(in HandlerSpec handler, string stageOpenGlobalName)
   {
      var skipped = handler.SkippedStageOpenGlobalNames.Array;

      for (var i = 0; i < skipped.Length; i++)
      {
         if (string.Equals(skipped[i], stageOpenGlobalName, StringComparison.Ordinal))
         {
            return true;
         }
      }

      return false;
   }

   private static void CollectMergedItems(
      ImmutableArray<DiscoveredCodeSpec> discovered,
      SequenceArray<StageSpec> externalStages,
      SequenceArray<DistributedEventSpec> referencedDistributedEvents,
      out List<HandlerSpec> allHandlers,
      out List<StreamHandlerSpec> allStreamHandlers,
      out List<EventHandlerSpec> allEventHandlers,
      out List<DistributedEventSpec> allDistributedEvents,
      out List<StageSpec> sortedStages,
      out List<CustomStageSpec> customStages,
      out bool hasLocalCustomStages,
      CancellationToken ct)
   {
      allHandlers = [];
      allStreamHandlers = [];
      allEventHandlers = [];
      allDistributedEvents = [];
      var stageMap = new Dictionary<string, StageSpec>(StringComparer.Ordinal);
      customStages = [];
      hasLocalCustomStages = false;

      for (var i = 0; i < referencedDistributedEvents.Length; i++)
      {
         allDistributedEvents.Add(referencedDistributedEvents[i]);
      }

      for (var i = 0; i < externalStages.Length; i++)
      {
         var st = externalStages[i];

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

      allHandlers.Sort(static (a, b) =>
      {
         var cmp = string.CompareOrdinal(a.RequestTypeGlobalName, b.RequestTypeGlobalName);

         if (cmp != 0)
         {
            return cmp;
         }

         cmp = string.CompareOrdinal(a.HandlerTypeGlobalName, b.HandlerTypeGlobalName);
         return cmp != 0 ? cmp : a.Kind.CompareTo(b.Kind);
      });

      allStreamHandlers.Sort(static (a, b) =>
      {
         var cmp = string.CompareOrdinal(a.QueryTypeGlobalName, b.QueryTypeGlobalName);
         return cmp != 0 ? cmp : string.CompareOrdinal(a.HandlerTypeGlobalName, b.HandlerTypeGlobalName);
      });

      allEventHandlers.Sort(static (a, b) =>
      {
         var cmp = string.CompareOrdinal(a.EventTypeGlobalName, b.EventTypeGlobalName);
         return cmp != 0 ? cmp : string.CompareOrdinal(a.HandlerTypeGlobalName, b.HandlerTypeGlobalName);
      });

      allDistributedEvents.Sort(static (a, b) =>
      {
         var cmp = string.CompareOrdinal(a.EventTypeGlobalName, b.EventTypeGlobalName);
         return cmp != 0 ? cmp : string.CompareOrdinal(a.Topic, b.Topic);
      });

      sortedStages = new List<StageSpec>(stageMap.Values);
      sortedStages.Sort(static (a, b) =>
      {
         var cmp = a.Order.CompareTo(b.Order);
         return cmp != 0 ? cmp : string.CompareOrdinal(a.OpenTypeGlobalName, b.OpenTypeGlobalName);
      });
   }

   private static int CompareDiagnosticSpecs(DiagnosticSpec a, DiagnosticSpec b)
   {
      var cmp = string.CompareOrdinal(a.DiagnosticId, b.DiagnosticId);

      if (cmp != 0)
      {
         return cmp;
      }

      var len = Math.Min(a.Arguments.Length, b.Arguments.Length);

      for (var i = 0; i < len; i++)
      {
         cmp = string.CompareOrdinal(a.Arguments[i], b.Arguments[i]);

         if (cmp != 0)
         {
            return cmp;
         }
      }

      cmp = a.Arguments.Length.CompareTo(b.Arguments.Length);

      if (cmp != 0)
      {
         return cmp;
      }

      var pathA = a.Location?.FilePath ?? string.Empty;
      var pathB = b.Location?.FilePath ?? string.Empty;
      cmp = string.CompareOrdinal(pathA, pathB);

      if (cmp != 0)
      {
         return cmp;
      }

      var startA = a.Location?.TextSpan.Start ?? -1;
      var startB = b.Location?.TextSpan.Start ?? -1;
      return startA.CompareTo(startB);
   }

   private static string MakeHandlerLocationKey(string requestGlobal, string handlerGlobal, RequestKind kind)
      => $"H|{(int)kind}|{requestGlobal}|{handlerGlobal}";

   private static string MakeStreamLocationKey(string queryGlobal, string handlerGlobal)
      => $"S|{queryGlobal}|{handlerGlobal}";

   private static bool HandlerSatisfiesStageConstraints(in StageSpec stage, in HandlerSpec handler)
   {
      if ((stage.RequiresFailureFactory && !handler.ResponseImplementsFailureFactory)
         || (stage.RequiresResultInspectable && !handler.ResponseImplementsResultInspectable))
      {
         return false;
      }

      return SatisfiesTypeConstraints(handler.RequestTraits, stage.RequestConstraints)
         && SatisfiesTypeConstraints(handler.ResponseTraits, stage.ResponseConstraints);
   }

   private static bool SatisfiesTypeConstraints(TypeTraitsSpec traits, TypeConstraintSpec constraints)
   {
      if ((constraints.Flags & TypeConstraintFlags.ReferenceType) != 0 && !traits.IsReferenceType)
      {
         return false;
      }

      if ((constraints.Flags & TypeConstraintFlags.ValueType) != 0 && !traits.IsNonNullableValueType)
      {
         return false;
      }

      if ((constraints.Flags & TypeConstraintFlags.Unmanaged) != 0 && !traits.IsUnmanagedType)
      {
         return false;
      }

      if ((constraints.Flags & TypeConstraintFlags.Constructor) != 0 && !traits.HasPublicParameterlessConstructor)
      {
         return false;
      }

      if ((constraints.Flags & TypeConstraintFlags.NotNull) != 0 && traits.IsNullableAnnotated)
      {
         return false;
      }

      var requiredTypes = constraints.RequiredTypeGlobalNames.Array;

      if (requiredTypes.Length > 0)
      {
         var assignable = traits.AssignableTypeGlobalNames.Array;

         for (var i = 0; i < requiredTypes.Length; i++)
         {
            var matched = false;

            for (var j = 0; j < assignable.Length; j++)
            {
               if (string.Equals(assignable[j], requiredTypes[i], StringComparison.Ordinal))
               {
                  matched = true;
                  break;
               }
            }

            if (!matched)
            {
               return false;
            }
         }
      }

      return true;
   }

   private static bool HasAnyUnsupportedStreamControl(in StreamHandlerSpec sh, List<StageSpec> sortedStages)
   {
      var queryAttrs = sh.QueryAttributeMetadataNames.Array;

      for (var a = 0; a < queryAttrs.Length; a++)
      {
         if (IsUnsupportedStreamAttribute(queryAttrs[a], sortedStages))
         {
            return true;
         }
      }

      var queryIfaces = sh.QueryInterfaceMetadataNames.Array;

      for (var f = 0; f < queryIfaces.Length; f++)
      {
         if (IsUnsupportedStreamInterface(queryIfaces[f], sortedStages))
         {
            return true;
         }
      }

      return false;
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
      IAssemblySymbol currentAssembly,
      LocationSpec? fallbackLocation,
      List<StageSpec> stages,
      List<DiagnosticSpec> diagnostics)
   {
      var location = fallbackLocation
         ?? (symbol.Locations.Length > 0 ? LocationSpec.FromLocation(symbol.Locations[0]) : null);

      if (symbol.TypeKind != TypeKind.Class
         || symbol.IsAbstract
         || symbol.Arity != 2
         || HasGenericContainingType(symbol)
         || (!isBuiltIn && !IsAccessibleFromCurrentAssembly(symbol, currentAssembly))
         || !ImplementsMatchingPipelineStage(symbol))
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
      string[] pipelines = [];
      string[] excludedPipelines = [];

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
            requiredAttrMetadata = GetMatchName(reqAttrSymbol);
         }
         else if (string.Equals(named.Key, "RequiresInterface", StringComparison.Ordinal)
            && named.Value.Value is INamedTypeSymbol reqIfaceSymbol)
         {
            requiredIfaceMetadata = GetMatchName(reqIfaceSymbol);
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

      var requestParam = symbol.TypeParameters[0];
      var responseParam = symbol.TypeParameters[1];

      if (!TryExtractTypeConstraints(
            requestParam,
            allowSelfFailureFactory: false,
            out var requestConstraints,
            out _,
            out _)
         || !TryExtractTypeConstraints(
            responseParam,
            allowSelfFailureFactory: true,
            out var responseConstraints,
            out var requiresFailureFactory,
            out var requiresResultInspectable))
      {
         diagnostics.Add(new DiagnosticSpec(
            InvalidStageDeclarationRule.Id,
            [symbol.Name],
            location));
         return;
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
         stageLifetime,
         requestConstraints,
         responseConstraints));
   }

   private static bool HasGenericContainingType(INamedTypeSymbol symbol)
   {
      for (var current = symbol.ContainingType; current is not null; current = current.ContainingType)
      {
         if (current.Arity > 0 || current.IsGenericType)
         {
            return true;
         }
      }

      return false;
   }

   private static bool ImplementsMatchingPipelineStage(INamedTypeSymbol symbol)
   {
      var interfaces = symbol.AllInterfaces;
      var reqParam = symbol.TypeParameters[0];
      var respParam = symbol.TypeParameters[1];

      for (var i = 0; i < interfaces.Length; i++)
      {
         var iface = interfaces[i];

         if (HasMetadataName(iface, PipelineStageInterfaceMetadata)
            && iface.TypeArguments.Length == 2
            && SymbolEqualityComparer.Default.Equals(iface.TypeArguments[0], reqParam)
            && SymbolEqualityComparer.Default.Equals(iface.TypeArguments[1], respParam))
         {
            return true;
         }
      }

      return false;
   }

   private static bool TryExtractTypeConstraints(
      ITypeParameterSymbol typeParam,
      bool allowSelfFailureFactory,
      out TypeConstraintSpec constraintSpec,
      out bool requiresFailureFactory,
      out bool requiresResultInspectable)
   {
      requiresFailureFactory = false;
      requiresResultInspectable = false;

      var flags = TypeConstraintFlags.None;

      if (typeParam.HasReferenceTypeConstraint)
      {
         flags |= TypeConstraintFlags.ReferenceType;
      }

      if (typeParam.HasValueTypeConstraint)
      {
         flags |= TypeConstraintFlags.ValueType;
      }

      if (typeParam.HasUnmanagedTypeConstraint)
      {
         flags |= TypeConstraintFlags.Unmanaged;
      }

      if (typeParam.HasConstructorConstraint)
      {
         flags |= TypeConstraintFlags.Constructor;
      }

      if (typeParam.HasNotNullConstraint)
      {
         flags |= TypeConstraintFlags.NotNull;
      }

      List<string>? requiredTypes = null;

      for (var i = 0; i < typeParam.ConstraintTypes.Length; i++)
      {
         var constraintType = typeParam.ConstraintTypes[i];

         if (constraintType is INamedTypeSymbol constraintNamed)
         {
            if (allowSelfFailureFactory
               && HasMetadataName(constraintNamed, FailureFactoryInterfaceMetadata)
               && constraintNamed.TypeArguments.Length == 1
               && SymbolEqualityComparer.Default.Equals(constraintNamed.TypeArguments[0], typeParam))
            {
               requiresFailureFactory = true;
               continue;
            }

            if (allowSelfFailureFactory && HasMetadataName(constraintNamed, ResultInspectableInterfaceMetadata))
            {
               requiresResultInspectable = true;
               continue;
            }
         }

         if (ContainsTypeParameter(constraintType))
         {
            constraintSpec = default;
            return false;
         }

         requiredTypes ??= [];
         requiredTypes.Add(constraintType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(GlobalTypeFormat));
      }

      if (requiredTypes is not null)
      {
         requiredTypes.Sort(StringComparer.Ordinal);
         constraintSpec = new TypeConstraintSpec(flags, new SequenceArray<string>(requiredTypes.ToArray()));
      }
      else
      {
         constraintSpec = new TypeConstraintSpec(flags, []);
      }

      return true;
   }

   private static string GetMatchName(INamedTypeSymbol symbol)
   {
      if (symbol.IsGenericType && !symbol.IsUnboundGenericType)
      {
         return symbol.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(GlobalTypeFormat);
      }

      return GetMetadataName(symbol);
   }

   private static bool ContainsTypeParameter(ITypeSymbol type)
   {
      if (type is ITypeParameterSymbol)
      {
         return true;
      }

      if (type is IArrayTypeSymbol arrayType)
      {
         return ContainsTypeParameter(arrayType.ElementType);
      }

      if (type is INamedTypeSymbol named)
      {
         for (var current = named; current is not null; current = current.ContainingType)
         {
            for (var i = 0; i < current.TypeArguments.Length; i++)
            {
               if (ContainsTypeParameter(current.TypeArguments[i]))
               {
                  return true;
               }
            }
         }
      }

      return false;
   }

   private static TypeTraitsSpec ExtractTypeTraits(ITypeSymbol type)
   {
      var isReferenceType = type.IsReferenceType;
      var isNullableValueType = type is INamedTypeSymbol nullableNamed
         && nullableNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
      var isNonNullableValueType = type.IsValueType && !isNullableValueType;
      var isUnmanagedType = type.IsUnmanagedType;
      var isNullableAnnotated = type.NullableAnnotation == NullableAnnotation.Annotated || isNullableValueType;

      var hasPublicParameterlessCtor = false;

      if (isNonNullableValueType)
      {
         hasPublicParameterlessCtor = true;

         if (type is INamedTypeSymbol structNamed)
         {
            IMethodSymbol? explicitZeroCtor = null;

            for (var i = 0; i < structNamed.InstanceConstructors.Length; i++)
            {
               var ctor = structNamed.InstanceConstructors[i];

               if (ctor.Parameters.Length == 0 && !ctor.IsImplicitlyDeclared)
               {
                  explicitZeroCtor = ctor;

                  if (ctor.DeclaredAccessibility != Accessibility.Public)
                  {
                     hasPublicParameterlessCtor = false;
                  }

                  break;
               }
            }

            if (hasPublicParameterlessCtor
               && HasRequiredMembers(structNamed)
               && (explicitZeroCtor is null || !HasSetsRequiredMembersAttribute(explicitZeroCtor)))
            {
               hasPublicParameterlessCtor = false;
            }
         }
      }
      else if (type is INamedTypeSymbol classNamed && !classNamed.IsAbstract && classNamed.TypeKind == TypeKind.Class)
      {
         var hasRequired = HasRequiredMembers(classNamed);

         for (var i = 0; i < classNamed.InstanceConstructors.Length; i++)
         {
            var ctor = classNamed.InstanceConstructors[i];

            if (ctor.Parameters.Length == 0 && ctor.DeclaredAccessibility == Accessibility.Public)
            {
               if (!hasRequired || HasSetsRequiredMembersAttribute(ctor))
               {
                  hasPublicParameterlessCtor = true;
               }

               break;
            }
         }
      }

      var assignableSet = new HashSet<string>(StringComparer.Ordinal);
      assignableSet.Add(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(GlobalTypeFormat));

      for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
      {
         assignableSet.Add(baseType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(GlobalTypeFormat));
      }

      var interfaces = type.AllInterfaces;

      for (var i = 0; i < interfaces.Length; i++)
      {
         assignableSet.Add(interfaces[i].WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(GlobalTypeFormat));
      }

      var assignable = new string[assignableSet.Count];
      assignableSet.CopyTo(assignable);
      Array.Sort(assignable, StringComparer.Ordinal);

      return new TypeTraitsSpec(
         isReferenceType,
         isNonNullableValueType,
         isUnmanagedType,
         hasPublicParameterlessCtor,
         isNullableAnnotated,
         new SequenceArray<string>(assignable));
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
      var lastPlus = shortName.LastIndexOf('+');

      if (lastPlus >= 0)
      {
         shortName = shortName.Substring(lastPlus + 1);
      }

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
      Compilation compilation,
      LocationSpec? location,
      List<DiagnosticSpec> diagnostics)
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

            if (a.AttributeClass.IsGenericType)
            {
               requestAttrs.Add(GetMatchName(a.AttributeClass));
            }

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
            var iface = allIfaces[i];
            requestIfaces.Add(GetMetadataName(iface));

            if (iface.IsGenericType)
            {
               requestIfaces.Add(GetMatchName(iface));
            }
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
         && ImplementsSelfFailureFactory(respNamed);

      var implementsResultInspectable = responseType is INamedTypeSymbol respInspectNamed
         && ImplementsInterface(respInspectNamed, ResultInspectableInterfaceMetadata);

      var requestTraits = ExtractTypeTraits(requestType);
      var responseTraits = ExtractTypeTraits(responseType);

      var httpEndpoint = ExtractHttpEndpointSpec(
         requestType,
         responseType,
         isStreamQuery: false,
         compilation,
         location,
         diagnostics,
         out var hasInvalidHttpBinding);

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
         requestTraits,
         responseTraits,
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
         hasInvalidHttpBinding);
   }

   private static bool ImplementsSelfFailureFactory(INamedTypeSymbol symbol)
   {
      var interfaces = symbol.AllInterfaces;

      for (var i = 0; i < interfaces.Length; i++)
      {
         var iface = interfaces[i];

         if (HasMetadataName(iface, FailureFactoryInterfaceMetadata)
            && iface.TypeArguments.Length == 1
            && SymbolEqualityComparer.Default.Equals(iface.TypeArguments[0], symbol))
         {
            return true;
         }
      }

      return false;
   }

   private static AuthMetadataSpec ExtractAuthMetadata(AttributeData attr)
   {
      string[] roles = [];
      string[] scopes = [];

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
         return [];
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
      bool isStreamQuery,
      Compilation compilation,
      LocationSpec? location,
      List<DiagnosticSpec> diagnostics,
      out bool hasInvalidBinding)
   {
      hasInvalidBinding = false;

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
         hasInvalidBinding = true;
         diagnostics.Add(new DiagnosticSpec(
            InvalidHttpEndpointBindingRule.Id,
            [reqNamed.Name, "HTTP method and route template must be non-empty strings."],
            location,
            $"{InvalidHttpEndpointBindingRule.Id}|{reqNamed.ToDisplayString(GlobalTypeFormat)}|empty_route"));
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
            if (!TryExtractBoundedEnumByte(named.Value.Value, maxInclusive: 4, out bodyMode))
            {
               hasInvalidBinding = true;
               diagnostics.Add(new DiagnosticSpec(
                  InvalidHttpEndpointBindingRule.Id,
                  [reqNamed.Name, "BodyMode specifies an unknown HttpBodyMode value."],
                  location,
                  $"{InvalidHttpEndpointBindingRule.Id}|{reqNamed.ToDisplayString(GlobalTypeFormat)}|bad_bodymode"));
            }
         }
         else if (string.Equals(named.Key, "ResponseMode", StringComparison.Ordinal)
            && named.Value.Value is not null)
         {
            if (!TryExtractBoundedEnumByte(named.Value.Value, maxInclusive: 1, out responseMode))
            {
               hasInvalidBinding = true;
               diagnostics.Add(new DiagnosticSpec(
                  InvalidHttpEndpointBindingRule.Id,
                  [reqNamed.Name, "ResponseMode specifies an unknown HttpResponseMode value."],
                  location,
                  $"{InvalidHttpEndpointBindingRule.Id}|{reqNamed.ToDisplayString(GlobalTypeFormat)}|bad_respmode"));
            }
         }
         else if (string.Equals(named.Key, "SseEventName", StringComparison.Ordinal)
            && named.Value.Value is string ev
            && !string.IsNullOrWhiteSpace(ev))
         {
            sseEventName = ev;
         }
      }

      if (isStreamQuery)
      {
         if (responseMode != 0)
         {
            hasInvalidBinding = true;
            diagnostics.Add(new DiagnosticSpec(
               InvalidHttpEndpointBindingRule.Id,
               [reqNamed.Name, "IStreamQuery<T> HTTP endpoints always stream Server-Sent Events and do not support HttpResponseMode.Pipe."],
               location,
               $"{InvalidHttpEndpointBindingRule.Id}|{reqNamed.ToDisplayString(GlobalTypeFormat)}|stream_respmode"));
         }

         if (successStatusCode != 0 && successStatusCode != 200)
         {
            hasInvalidBinding = true;
            diagnostics.Add(new DiagnosticSpec(
               InvalidHttpEndpointBindingRule.Id,
               [reqNamed.Name, "IStreamQuery<T> SSE endpoints only support HTTP 200 success status."],
               location,
               $"{InvalidHttpEndpointBindingRule.Id}|{reqNamed.ToDisplayString(GlobalTypeFormat)}|stream_status"));
         }
      }

      var responseIsPipelineResult = false;
      var responseIsPipelineUnit = false;
      var responseInnerGlobal = responseType.ToDisplayString(GlobalTypeFormat);

      if (!isStreamQuery && responseType is INamedTypeSymbol respNamed)
      {
         if (HasMetadataName(respNamed, PipelineResultMetadata) && respNamed.TypeArguments.Length == 1)
         {
            responseIsPipelineResult = true;
            var inner = respNamed.TypeArguments[0];
            responseInnerGlobal = inner.ToDisplayString(GlobalTypeFormat);
            responseIsPipelineUnit = inner is INamedTypeSymbol innerNamed
               && HasMetadataName(innerNamed, PipelineUnitMetadata);
         }
         else if (HasMetadataName(respNamed, PipelineUnitMetadata))
         {
            responseIsPipelineUnit = true;
         }
      }

      var canUseWith = reqNamed.IsRecord || reqNamed.TypeKind == TypeKind.Struct;
      var parameters = ExtractHttpParameters(
         reqNamed,
         method,
         route,
         bodyMode,
         canUseWith,
         compilation,
         location,
         diagnostics,
         out var effectiveBodyMode,
         ref hasInvalidBinding);

      return new HttpEndpointSpec(
         true,
         method,
         route,
         successStatusCode,
         effectiveBodyMode,
         responseMode,
         sseEventName,
         responseIsPipelineResult,
         responseIsPipelineUnit,
         responseInnerGlobal,
         canUseWith,
         parameters);
   }

   private static bool TryExtractBoundedEnumByte(object rawValue, byte maxInclusive, out byte result)
   {
      long numeric;

      switch (rawValue)
      {
         case byte b:
            numeric = b;
            break;
         case sbyte sb:
            numeric = sb;
            break;
         case short s:
            numeric = s;
            break;
         case ushort us:
            numeric = us;
            break;
         case int i:
            numeric = i;
            break;
         case uint ui:
            numeric = ui;
            break;
         case long l:
            numeric = l;
            break;
         case ulong ul when ul <= maxInclusive:
            numeric = (long)ul;
            break;
         default:
            result = 0;
            return false;
      }

      if (numeric < 0 || numeric > maxInclusive)
      {
         result = 0;
         return false;
      }

      result = (byte)numeric;
      return true;
   }

   private static SequenceArray<HttpParamSpec> ExtractHttpParameters(
      INamedTypeSymbol reqNamed,
      string method,
      string route,
      byte explicitBodyMode,
      bool canUseWith,
      Compilation compilation,
      LocationSpec? location,
      List<DiagnosticSpec> diagnostics,
      out byte effectiveBodyMode,
      ref bool hasInvalidBinding)
   {
      var currentAssembly = compilation.Assembly;
      var reqGlobal = reqNamed.ToDisplayString(GlobalTypeFormat);
      var properties = new List<IPropertySymbol>();
      var propByName = new Dictionary<string, IPropertySymbol>(StringComparer.OrdinalIgnoreCase);
      var requiredFields = new List<IFieldSymbol>();

      for (var current = reqNamed;
         current is not null && current.SpecialType != SpecialType.System_Object && current.SpecialType != SpecialType.System_ValueType;
         current = current.BaseType)
      {
         var members = current.GetMembers();

         for (var i = 0; i < members.Length; i++)
         {
            if (members[i] is IPropertySymbol prop
               && !prop.IsStatic
               && !prop.IsIndexer
               && IsMemberAccessible(prop, currentAssembly)
               && !propByName.ContainsKey(prop.Name))
            {
               properties.Add(prop);
               propByName[prop.Name] = prop;
            }
            else if (members[i] is IFieldSymbol field
               && !field.IsStatic
               && field.IsRequired)
            {
               requiredFields.Add(field);
            }
         }
      }

      var hasRequiredMembers = HasRequiredMembers(reqNamed);
      var ctor = FindPrimaryConstructor(reqNamed, currentAssembly, hasRequiredMembers);
      var ctorSetsRequired = ctor is not null && HasSetsRequiredMembersAttribute(ctor);
      var result = new List<HttpParamSpec>();
      var coveredProperties = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      var isBodyVerb = string.Equals(method, "POST", StringComparison.Ordinal)
         || string.Equals(method, "PUT", StringComparison.Ordinal)
         || string.Equals(method, "PATCH", StringComparison.Ordinal);

      var hasExplicitFormParam = HasAnyExplicitFormParam(ctor, properties, currentAssembly);

      if (hasExplicitFormParam && explicitBodyMode is 1 or 2 or 3)
      {
         hasInvalidBinding = true;
         diagnostics.Add(new DiagnosticSpec(
            InvalidHttpEndpointBindingRule.Id,
            [reqNamed.Name, "[FromFormParam] cannot be combined with explicit HttpBodyMode.None, HttpBodyMode.Json, or HttpBodyMode.Pipe."],
            location,
            $"{InvalidHttpEndpointBindingRule.Id}|{reqGlobal}|form_conflict"));
      }

      effectiveBodyMode = explicitBodyMode == 0 && hasExplicitFormParam
         ? (byte)4
         : explicitBodyMode;

      if (ctor is not null)
      {
         var ctorParams = ctor.Parameters;

         for (var i = 0; i < ctorParams.Length; i++)
         {
            var param = ctorParams[i];
            propByName.TryGetValue(param.Name, out var matchingProp);

            if (matchingProp is not null && (!matchingProp.IsRequired || ctorSetsRequired))
            {
               coveredProperties.Add(matchingProp.Name);
            }

            ClassifyScalarType(param.Type, out var scalarKind, out var typeGlobalName, out var isNullable);
            var propName = matchingProp?.Name ?? param.Name;
            var source = HttpParamSource.Body;
            var wireName = param.Name;
            var hasExplicit = TryExtractExplicitParamSource(param, matchingProp, out var explicitSource, out var explicitWire);

            if (hasExplicit)
            {
               source = explicitSource;

               if (scalarKind == HttpScalarKind.Unsupported)
               {
                  hasInvalidBinding = true;
                  diagnostics.Add(new DiagnosticSpec(
                     InvalidHttpEndpointBindingRule.Id,
                     [reqNamed.Name, $"Parameter '{param.Name}' of type '{typeGlobalName}' cannot be bound from {source}. Supported types are built-in scalars, enums, and ISpanParsable<T> types."],
                     location,
                     $"{InvalidHttpEndpointBindingRule.Id}|{reqGlobal}|param|{param.Name}"));
               }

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

               if (scalarKind == HttpScalarKind.Unsupported)
               {
                  hasInvalidBinding = true;
                  diagnostics.Add(new DiagnosticSpec(
                     InvalidHttpEndpointBindingRule.Id,
                     [reqNamed.Name, $"Route parameter '{param.Name}' of type '{typeGlobalName}' is not a supported scalar or ISpanParsable<T> type."],
                     location,
                     $"{InvalidHttpEndpointBindingRule.Id}|{reqGlobal}|route|{param.Name}"));
               }
            }
            else if (effectiveBodyMode == 4)
            {
               source = scalarKind != HttpScalarKind.Unsupported
                  ? HttpParamSource.Form
                  : HttpParamSource.Body;
            }
            else if (effectiveBodyMode == 1 || effectiveBodyMode == 3 || (effectiveBodyMode == 0 && !isBodyVerb))
            {
               source = scalarKind != HttpScalarKind.Unsupported
                  ? HttpParamSource.Query
                  : HttpParamSource.Body;
            }

            var hasDefault = param.HasExplicitDefaultValue;
            var defaultLiteral = hasDefault
               ? FormatDefaultLiteral(param.ExplicitDefaultValue, scalarKind, typeGlobalName, isNullable)
               : (isNullable ? "null" : "default!");

            var setterAccessible = matchingProp is not null && IsAccessiblePropertySetter(matchingProp.SetMethod, currentAssembly);
            var canAssignAfterCtor = setterAccessible && !matchingProp!.SetMethod!.IsInitOnly;
            var canAssignInWith = setterAccessible;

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
               IsConstructorParameter: true,
               CanAssignAfterConstruction: canAssignAfterCtor,
               CanAssignInWithExpression: canAssignInWith));
         }
      }

      for (var i = 0; i < properties.Count; i++)
      {
         var prop = properties[i];

         if (coveredProperties.Contains(prop.Name))
         {
            continue;
         }

         var setterAccessible = IsAccessiblePropertySetter(prop.SetMethod, currentAssembly);
         var hasExplicit = TryExtractExplicitParamSource(prop, null, out var source, out var explicitWire);

         if (!setterAccessible)
         {
            if (hasExplicit)
            {
               hasInvalidBinding = true;
               diagnostics.Add(new DiagnosticSpec(
                  InvalidHttpEndpointBindingRule.Id,
                  [reqNamed.Name, $"Property '{prop.Name}' declares an explicit {source} binding attribute but does not have an accessible setter."],
                  location,
                  $"{InvalidHttpEndpointBindingRule.Id}|{reqGlobal}|inaccessible_setter|{prop.Name}"));
            }
            else if (prop.IsRequired && !ctorSetsRequired)
            {
               hasInvalidBinding = true;
               diagnostics.Add(new DiagnosticSpec(
                  InvalidHttpEndpointBindingRule.Id,
                  [reqNamed.Name, $"Required property '{prop.Name}' does not have an accessible setter for HTTP endpoint binding."],
                  location,
                  $"{InvalidHttpEndpointBindingRule.Id}|{reqGlobal}|req_inaccessible_setter|{prop.Name}"));
            }

            continue;
         }

         ClassifyScalarType(prop.Type, out var scalarKind, out var typeGlobalName, out var isNullable);
         var wireName = prop.Name;

         if (hasExplicit)
         {
            if (scalarKind == HttpScalarKind.Unsupported)
            {
               hasInvalidBinding = true;
               diagnostics.Add(new DiagnosticSpec(
                  InvalidHttpEndpointBindingRule.Id,
                  [reqNamed.Name, $"Property '{prop.Name}' of type '{typeGlobalName}' cannot be bound from {source}. Supported types are built-in scalars, enums, and ISpanParsable<T> types."],
                  location,
                  $"{InvalidHttpEndpointBindingRule.Id}|{reqGlobal}|prop|{prop.Name}"));
            }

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

            if (scalarKind == HttpScalarKind.Unsupported)
            {
               hasInvalidBinding = true;
               diagnostics.Add(new DiagnosticSpec(
                  InvalidHttpEndpointBindingRule.Id,
                  [reqNamed.Name, $"Route property '{prop.Name}' of type '{typeGlobalName}' is not a supported scalar or ISpanParsable<T> type."],
                  location,
                  $"{InvalidHttpEndpointBindingRule.Id}|{reqGlobal}|route_prop|{prop.Name}"));
            }
         }
         else if (effectiveBodyMode == 4 && scalarKind != HttpScalarKind.Unsupported)
         {
            source = HttpParamSource.Form;
         }
         else if ((effectiveBodyMode == 1 || effectiveBodyMode == 3 || (effectiveBodyMode == 0 && !isBodyVerb))
            && scalarKind != HttpScalarKind.Unsupported)
         {
            source = HttpParamSource.Query;
         }
         else if (effectiveBodyMode == 2 || (isBodyVerb && effectiveBodyMode == 0))
         {
            source = HttpParamSource.Body;
         }
         else
         {
            if (prop.IsRequired && !ctorSetsRequired)
            {
               hasInvalidBinding = true;
               diagnostics.Add(new DiagnosticSpec(
                  InvalidHttpEndpointBindingRule.Id,
                  [reqNamed.Name, $"Required property '{prop.Name}' of type '{typeGlobalName}' cannot be bound on this non-JSON endpoint."],
                  location,
                  $"{InvalidHttpEndpointBindingRule.Id}|{reqGlobal}|req_prop|{prop.Name}"));
            }

            continue;
         }

         var hasDefault = TryExtractPropertyDefault(
            prop,
            compilation,
            scalarKind,
            typeGlobalName,
            isNullable,
            out var defaultLiteral);

         var canAssignAfterCtor = !prop.SetMethod!.IsInitOnly;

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
            IsConstructorParameter: false,
            CanAssignAfterConstruction: canAssignAfterCtor,
            CanAssignInWithExpression: true));
      }

      var willReadForm = effectiveBodyMode == 4 || HasFormSource(result);
      var willReadJson = !willReadForm && WillReadJsonBody(method, effectiveBodyMode, result);

      if (willReadJson)
      {
         for (var i = 0; i < result.Count; i++)
         {
            var p = result[i];

            if (p.Source == HttpParamSource.Body || p.ScalarKind == HttpScalarKind.Unsupported)
            {
               continue;
            }

            var canAssign = canUseWith ? p.CanAssignInWithExpression : p.CanAssignAfterConstruction;

            if (!canAssign)
            {
               hasInvalidBinding = true;
               diagnostics.Add(new DiagnosticSpec(
                  InvalidHttpEndpointBindingRule.Id,
                  [reqNamed.Name, $"Hybrid JSON + {p.Source} binding for '{p.PropertyName}' requires a record/struct with an accessible set/init property or a class with an accessible mutable set accessor."],
                  location,
                  $"{InvalidHttpEndpointBindingRule.Id}|{reqGlobal}|hybrid|{p.PropertyName}"));
            }
         }
      }
      else
      {
         if (ctor is null)
         {
            hasInvalidBinding = true;
            diagnostics.Add(new DiagnosticSpec(
               InvalidHttpEndpointBindingRule.Id,
               [reqNamed.Name, "Request type has no accessible constructor for HTTP endpoint binding."],
               location,
               $"{InvalidHttpEndpointBindingRule.Id}|{reqGlobal}|no_ctor"));
         }

         if (!ctorSetsRequired && requiredFields.Count > 0)
         {
            for (var i = 0; i < requiredFields.Count; i++)
            {
               hasInvalidBinding = true;
               diagnostics.Add(new DiagnosticSpec(
                  InvalidHttpEndpointBindingRule.Id,
                  [reqNamed.Name, $"Required field '{requiredFields[i].Name}' cannot be initialized by HTTP endpoint binding; declare a property or [SetsRequiredMembers] constructor instead."],
                  location,
                  $"{InvalidHttpEndpointBindingRule.Id}|{reqGlobal}|req_field|{requiredFields[i].Name}"));
            }
         }

         for (var i = 0; i < result.Count; i++)
         {
            var p = result[i];

            if (p.IsConstructorParameter
               && p.Source == HttpParamSource.Body
               && !p.IsNullable
               && !p.HasDefaultValue)
            {
               hasInvalidBinding = true;
               diagnostics.Add(new DiagnosticSpec(
                  InvalidHttpEndpointBindingRule.Id,
                  [reqNamed.Name, $"Constructor parameter '{p.ParameterName}' of type '{p.TypeGlobalName}' cannot be bound on this non-JSON endpoint."],
                  location,
                  $"{InvalidHttpEndpointBindingRule.Id}|{reqGlobal}|unbound_ctor_param|{p.ParameterName}"));
            }
         }
      }

      return new SequenceArray<HttpParamSpec>(result.ToArray());
   }

   private static bool HasFormSource(List<HttpParamSpec> parameters)
   {
      for (var i = 0; i < parameters.Count; i++)
      {
         if (parameters[i].Source == HttpParamSource.Form)
         {
            return true;
         }
      }

      return false;
   }

   private static bool WillReadJsonBody(string method, byte bodyMode, List<HttpParamSpec> parameters)
   {
      if (bodyMode is 1 or 3 or 4)
      {
         return false;
      }

      if (bodyMode == 2)
      {
         return true;
      }

      var isBodyVerb = string.Equals(method, "POST", StringComparison.Ordinal)
         || string.Equals(method, "PUT", StringComparison.Ordinal)
         || string.Equals(method, "PATCH", StringComparison.Ordinal);

      if (!isBodyVerb)
      {
         return false;
      }

      for (var i = 0; i < parameters.Count; i++)
      {
         if (parameters[i].Source == HttpParamSource.Body)
         {
            return true;
         }
      }

      return false;
   }

   private static bool TryExtractPropertyDefault(
      IPropertySymbol prop,
      Compilation compilation,
      HttpScalarKind scalarKind,
      string typeGlobalName,
      bool isNullable,
      out string defaultLiteral)
   {
      defaultLiteral = isNullable ? "null" : "default!";

      if (prop.DeclaringSyntaxReferences.Length == 0)
      {
         return false;
      }

      if (prop.DeclaringSyntaxReferences[0].GetSyntax() is not PropertyDeclarationSyntax { Initializer.Value: { } initExpr })
      {
         return false;
      }

      if (initExpr is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.DefaultLiteralExpression })
      {
         defaultLiteral = isNullable ? "null" : "default!";
         return true;
      }

      var tree = initExpr.SyntaxTree;

      if (compilation.ContainsSyntaxTree(tree))
      {
         var model = compilation.GetSemanticModel(tree);
         var constant = model.GetConstantValue(initExpr);

         if (constant.HasValue)
         {
            defaultLiteral = FormatDefaultLiteral(constant.Value, scalarKind, typeGlobalName, isNullable);
            return true;
         }

         if (initExpr is DefaultExpressionSyntax defaultExpr)
         {
            var defaultType = model.GetTypeInfo(defaultExpr).Type;
            var isNullableDefault = defaultType is null
               || defaultType.NullableAnnotation == NullableAnnotation.Annotated
               || (defaultType is INamedTypeSymbol dn && dn.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T);

            defaultLiteral = isNullableDefault ? "null" : $"default({typeGlobalName})";
            return true;
         }

         if (model.GetSymbolInfo(initExpr).Symbol is IFieldSymbol field
            && field.IsStatic
            && field.IsReadOnly
            && field.ContainingType is not null)
         {
            var containerMeta = GetMetadataName(field.ContainingType);

            if (string.Equals(containerMeta, "System.String", StringComparison.Ordinal)
               && string.Equals(field.Name, "Empty", StringComparison.Ordinal))
            {
               defaultLiteral = "\"\"";
               return true;
            }

            if (string.Equals(containerMeta, "System.Guid", StringComparison.Ordinal)
               && string.Equals(field.Name, "Empty", StringComparison.Ordinal))
            {
               defaultLiteral = "global::System.Guid.Empty";
               return true;
            }

            if (string.Equals(containerMeta, "System.TimeSpan", StringComparison.Ordinal)
               && string.Equals(field.Name, "Zero", StringComparison.Ordinal))
            {
               defaultLiteral = "global::System.TimeSpan.Zero";
               return true;
            }
         }
      }

      if (initExpr is LiteralExpressionSyntax lit)
      {
         defaultLiteral = lit.Token.Text;
         return true;
      }

      return false;
   }

   private static bool HasAnyExplicitFormParam(
      IMethodSymbol? ctor,
      List<IPropertySymbol> properties,
      IAssemblySymbol currentAssembly)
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
         if (IsAccessiblePropertySetter(properties[i].SetMethod, currentAssembly)
            && FindAttribute(properties[i], FromFormParamAttributeMetadata) is not null)
         {
            return true;
         }
      }

      return false;
   }

   private static bool HasRequiredMembers(INamedTypeSymbol type)
   {
      for (var current = type;
         current is not null && current.SpecialType != SpecialType.System_Object && current.SpecialType != SpecialType.System_ValueType;
         current = current.BaseType)
      {
         var members = current.GetMembers();

         for (var i = 0; i < members.Length; i++)
         {
            if ((members[i] is IPropertySymbol { IsStatic: false, IsRequired: true })
               || (members[i] is IFieldSymbol { IsStatic: false, IsRequired: true }))
            {
               return true;
            }
         }
      }

      return false;
   }

   private static bool HasSetsRequiredMembersAttribute(IMethodSymbol ctor)
      => FindAttribute(ctor, SetsRequiredMembersAttributeMetadata) is not null;

   private static bool IsMemberAccessible(ISymbol member, IAssemblySymbol currentAssembly)
      => member.DeclaredAccessibility == Accessibility.Public
         || (member.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal
            && (SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, currentAssembly)
               || member.ContainingAssembly.GivesAccessTo(currentAssembly)));

   private static bool IsAccessiblePropertySetter(IMethodSymbol? setMethod, IAssemblySymbol currentAssembly)
      => setMethod is not null && IsMemberAccessible(setMethod, currentAssembly);

   private static IMethodSymbol? FindPrimaryConstructor(
      INamedTypeSymbol reqNamed,
      IAssemblySymbol currentAssembly,
      bool hasRequiredMembers)
   {
      IMethodSymbol? best = null;
      var bestSetsRequired = false;
      var bestIsPublic = false;
      var bestSignature = string.Empty;
      var ctors = reqNamed.InstanceConstructors;

      for (var i = 0; i < ctors.Length; i++)
      {
         var ctor = ctors[i];

         if (!IsMemberAccessible(ctor, currentAssembly))
         {
            continue;
         }

         if (ctor.Parameters.Length == 1
            && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, reqNamed))
         {
            continue;
         }

         var isPublic = ctor.DeclaredAccessibility == Accessibility.Public;
         var setsRequired = hasRequiredMembers && HasSetsRequiredMembersAttribute(ctor);
         var signature = BuildCtorSignatureKey(ctor);

         if (best is null)
         {
            best = ctor;
            bestSetsRequired = setsRequired;
            bestIsPublic = isPublic;
            bestSignature = signature;
            continue;
         }

         if (hasRequiredMembers)
         {
            if (setsRequired != bestSetsRequired)
            {
               if (setsRequired)
               {
                  best = ctor;
                  bestSetsRequired = true;
                  bestIsPublic = isPublic;
                  bestSignature = signature;
               }

               continue;
            }

            if (!setsRequired)
            {
               if (ctor.Parameters.Length == 0 && best.Parameters.Length > 0)
               {
                  best = ctor;
                  bestIsPublic = isPublic;
                  bestSignature = signature;
                  continue;
               }

               if (best.Parameters.Length == 0 && ctor.Parameters.Length > 0)
               {
                  continue;
               }
            }
         }

         var better = ctor.Parameters.Length > best.Parameters.Length
            || (ctor.Parameters.Length == best.Parameters.Length && isPublic && !bestIsPublic)
            || (ctor.Parameters.Length == best.Parameters.Length
               && isPublic == bestIsPublic
               && string.CompareOrdinal(signature, bestSignature) < 0);

         if (better)
         {
            best = ctor;
            bestSetsRequired = setsRequired;
            bestIsPublic = isPublic;
            bestSignature = signature;
         }
      }

      return best;
   }

   private static string BuildCtorSignatureKey(IMethodSymbol ctor)
   {
      if (ctor.Parameters.Length == 0)
      {
         return string.Empty;
      }

      var parts = new string[ctor.Parameters.Length];

      for (var i = 0; i < ctor.Parameters.Length; i++)
      {
         parts[i] = ctor.Parameters[i].Type.ToDisplayString(GlobalTypeFormat);
      }

      return string.Join(",", parts);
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
         SpecialType.System_Single => HttpScalarKind.Single,
         _ => ClassifyExtendedScalarType(effective)
      };
   }

   private static HttpScalarKind ClassifyExtendedScalarType(ITypeSymbol effective)
   {
      if (effective is not INamedTypeSymbol effectiveNamed)
      {
         return HttpScalarKind.Unsupported;
      }

      var meta = GetMetadataName(effectiveNamed);

      if (string.Equals(meta, "System.Guid", StringComparison.Ordinal))
      {
         return HttpScalarKind.Guid;
      }

      if (string.Equals(meta, "System.DateTimeOffset", StringComparison.Ordinal))
      {
         return HttpScalarKind.DateTimeOffset;
      }

      if (string.Equals(meta, "System.DateOnly", StringComparison.Ordinal))
      {
         return HttpScalarKind.DateOnly;
      }

      if (string.Equals(meta, "System.TimeOnly", StringComparison.Ordinal))
      {
         return HttpScalarKind.TimeOnly;
      }

      if (ImplementsSelfSpanParsable(effectiveNamed))
      {
         return HttpScalarKind.SpanParsable;
      }

      return HttpScalarKind.Unsupported;
   }

   private static bool ImplementsSelfSpanParsable(INamedTypeSymbol symbol)
   {
      if (symbol.TypeKind == TypeKind.Interface || symbol.IsAbstract)
      {
         return false;
      }

      var interfaces = symbol.AllInterfaces;

      for (var i = 0; i < interfaces.Length; i++)
      {
         var iface = interfaces[i];

         if (HasMetadataName(iface, SpanParsableInterfaceMetadata)
            && iface.TypeArguments.Length == 1
            && SymbolEqualityComparer.Default.Equals(iface.TypeArguments[0], symbol))
         {
            return true;
         }
      }

      return false;
   }

   private static string FormatDefaultLiteral(
      object? rawDefault,
      HttpScalarKind scalarKind,
      string typeGlobalName,
      bool isNullable)
   {
      if (rawDefault is null)
      {
         return isNullable ? "null" : "default!";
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

      if (rawDefault is short i16)
      {
         return $"(short){i16.ToString(CultureInfo.InvariantCulture)}";
      }

      if (rawDefault is ushort u16)
      {
         return $"(ushort){u16.ToString(CultureInfo.InvariantCulture)}";
      }

      if (rawDefault is byte u8)
      {
         return $"(byte){u8.ToString(CultureInfo.InvariantCulture)}";
      }

      if (rawDefault is sbyte i8)
      {
         return $"(sbyte){i8.ToString(CultureInfo.InvariantCulture)}";
      }

      if (rawDefault is uint u32)
      {
         return u32.ToString(CultureInfo.InvariantCulture) + "u";
      }

      if (rawDefault is ulong u64)
      {
         return u64.ToString(CultureInfo.InvariantCulture) + "UL";
      }

      if (rawDefault is char ch)
      {
         return FormatCharLiteral(ch);
      }

      if (rawDefault is float f)
      {
         if (float.IsNaN(f))
         {
            return "float.NaN";
         }

         if (float.IsPositiveInfinity(f))
         {
            return "float.PositiveInfinity";
         }

         if (float.IsNegativeInfinity(f))
         {
            return "float.NegativeInfinity";
         }

         return f.ToString("R", CultureInfo.InvariantCulture) + "f";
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

      return isNullable ? "null" : "default!";
   }

   private static string FormatCharLiteral(char ch)
      => ch switch
      {
         '\'' => "'\\''",
         '\\' => "'\\\\'",
         '\0' => "'\\0'",
         '\r' => "'\\r'",
         '\n' => "'\\n'",
         '\t' => "'\\t'",
         >= '\x20' and <= '\x7E' => $"'{ch}'",
         _ => "'\\u" + ((int)ch).ToString("X4", CultureInfo.InvariantCulture) + "'"
      };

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

         if (open + 1 < route.Length && route[open + 1] == '{')
         {
            index = open + 2;
            continue;
         }

         var depth = 1;
         var close = -1;

         for (var i = open + 1; i < route.Length; i++)
         {
            var c = route[i];

            if (c == '{')
            {
               if (i + 1 < route.Length && route[i + 1] == '{')
               {
                  i++;
                  continue;
               }

               depth++;
            }
            else if (c == '}')
            {
               if (i + 1 < route.Length && route[i + 1] == '}')
               {
                  i++;
                  continue;
               }

               depth--;

               if (depth == 0)
               {
                  close = i;
                  break;
               }
            }
         }

         if (close < 0)
         {
            break;
         }

         var rawToken = route.Substring(open + 1, close - open - 1).Trim();
         var colon = rawToken.IndexOf(':');
         var equals = rawToken.IndexOf('=');
         var cut = -1;

         if (colon >= 0 && equals >= 0)
         {
            cut = Math.Min(colon, equals);
         }
         else if (colon >= 0)
         {
            cut = colon;
         }
         else if (equals >= 0)
         {
            cut = equals;
         }

         if (cut >= 0)
         {
            rawToken = rawToken.Substring(0, cut).Trim();
         }

         while (rawToken.StartsWith("*", StringComparison.Ordinal))
         {
            rawToken = rawToken.Substring(1).TrimStart();
         }

         if (rawToken.EndsWith("?", StringComparison.Ordinal))
         {
            rawToken = rawToken.Substring(0, rawToken.Length - 1).TrimEnd();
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

   private static bool ContainsErrorType(ITypeSymbol type)
   {
      if (type.TypeKind == TypeKind.Error || type is IErrorTypeSymbol)
      {
         return true;
      }

      if (type is IArrayTypeSymbol arrayType)
      {
         return ContainsErrorType(arrayType.ElementType);
      }

      if (type is INamedTypeSymbol named)
      {
         for (var current = named; current is not null; current = current.ContainingType)
         {
            for (var i = 0; i < current.TypeArguments.Length; i++)
            {
               if (ContainsErrorType(current.TypeArguments[i]))
               {
                  return true;
               }
            }
         }
      }

      return false;
   }

   private static bool IsAccessibleFromCurrentAssembly(ITypeSymbol type, IAssemblySymbol currentAssembly)
   {
      if (type is IArrayTypeSymbol arrayType)
      {
         return IsAccessibleFromCurrentAssembly(arrayType.ElementType, currentAssembly);
      }

      if (type is IPointerTypeSymbol or IFunctionPointerTypeSymbol or IErrorTypeSymbol)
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
         if (current.IsFileLocal)
         {
            return false;
         }

         switch (current.DeclaredAccessibility)
         {
            case Accessibility.Public:
               break;
            case Accessibility.Internal:
            case Accessibility.ProtectedOrInternal:
               if (!SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, currentAssembly)
                  && !current.ContainingAssembly.GivesAccessTo(currentAssembly))
               {
                  return false;
               }
               break;
            default:
               return false;
         }

         var currentArgs = current.TypeArguments;

         for (var i = 0; i < currentArgs.Length; i++)
         {
            if (!IsAccessibleFromCurrentAssembly(currentArgs[i], currentAssembly))
            {
               return false;
            }
         }
      }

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
         if (current.IsFileLocal || current.DeclaredAccessibility != Accessibility.Public)
         {
            return false;
         }

         var currentArgs = current.TypeArguments;

         for (var i = 0; i < currentArgs.Length; i++)
         {
            if (!IsPubliclyAccessible(currentArgs[i]))
            {
               return false;
            }
         }
      }

      return true;
   }
}
