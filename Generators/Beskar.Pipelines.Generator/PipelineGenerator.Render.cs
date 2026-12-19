using Beskar.Pipelines.Generator.Helpers.Diagnostics;
using Beskar.Pipelines.Generator.Helpers.Memory;
using Beskar.Pipelines.Generator.Models;
using Beskar.Pipelines.Generator.Rendering;
using Microsoft.CodeAnalysis;

namespace Beskar.Pipelines.Generator;

public sealed partial class PipelineGenerator
{
   private static void RenderDiagnostics(SourceProductionContext context, SequenceArray<DiagnosticSpec> diagnostics)
      => context.DispatchDiagnostics(DiagnosticDescriptors, diagnostics);

   private static void RenderSources(SourceProductionContext context, PipelineAssemblySpec? maybeSpec)
   {
      if (!maybeSpec.HasValue)
      {
         return;
      }

      var spec = maybeSpec.Value;

      var builderRenderer = new PipelineBuilderRenderer(context, in spec);
      builderRenderer.Render("BeskarPipelines.Builder.g.cs");

      var dispatchRenderer = new PipelineDispatchRenderer(context, in spec);
      dispatchRenderer.Render("BeskarPipelines.Dispatch.g.cs");

      if (spec.HasAspNetCoreAdapter && HasAnyHttpEndpoint(in spec))
      {
         var aspNetRenderer = new PipelineAspNetEndpointRenderer(context, in spec);
         aspNetRenderer.Render("BeskarPipelines.AspNetCore.g.cs");
      }
   }

   private static bool HasAnyHttpEndpoint(in PipelineAssemblySpec spec)
   {
      var handlers = spec.Handlers.Array;

      for (var i = 0; i < handlers.Length; i++)
      {
         if (handlers[i].HttpEndpoint.IsPresent)
         {
            return true;
         }
      }

      var streams = spec.StreamHandlers.Array;

      for (var i = 0; i < streams.Length; i++)
      {
         if (streams[i].HttpEndpoint.IsPresent)
         {
            return true;
         }
      }

      return false;
   }
}
