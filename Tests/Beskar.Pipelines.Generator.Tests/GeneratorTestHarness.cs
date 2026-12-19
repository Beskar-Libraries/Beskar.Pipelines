using System.Collections.Immutable;
using System.Text.Json;
using Beskar.Audit.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.Pipelines.AspNetCore.Http;
using Beskar.Pipelines.Audit.Stages;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.FeatureFlags.Stages;
using Beskar.Pipelines.Stages;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Generator.Tests;

internal static class GeneratorTestHarness
{
   private static readonly ImmutableArray<MetadataReference> BaseReferences = BuildBaseReferences();

   public static CSharpCompilation CreateCompilation(string source, bool includeAspNetCore = true)
   {
      var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
      var refs = includeAspNetCore
         ? BaseReferences
         : BaseReferences.Where(static r => !r.Display!.Contains("Beskar.Pipelines.AspNetCore", StringComparison.OrdinalIgnoreCase)).ToImmutableArray();

      return CSharpCompilation.Create(
         "GeneratorTestAssembly",
         [tree],
         refs,
         new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
   }

   public static (GeneratorDriver Driver, GeneratorDriverRunResult Result) Run(CSharpCompilation compilation)
   {
      var generator = new PipelineGenerator().AsSourceGenerator();
      var driver = CSharpGeneratorDriver.Create(
         [generator],
         parseOptions: new CSharpParseOptions(LanguageVersion.Preview),
         driverOptions: new GeneratorDriverOptions(
            disabledOutputs: IncrementalGeneratorOutputKind.None,
            trackIncrementalGeneratorSteps: true));

      var updatedDriver = driver.RunGenerators(compilation);
      return (updatedDriver, updatedDriver.GetRunResult());
   }

   private static ImmutableArray<MetadataReference> BuildBaseReferences()
   {
      var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

      if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
      {
         foreach (var p in tpa.Split(Path.PathSeparator))
         {
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
            {
               paths.Add(p);
            }
         }
      }

      Type[] explicitTypes =
      [
         typeof(object),
         typeof(JsonSerializer),
         typeof(IServiceCollection),
         typeof(ICommand<>),
         typeof(CorrelationStage<,>),
         typeof(PipelineHttpBindingHelper),
         typeof(AuditStage<,>),
         typeof(FeatureGateStage<,>),
         typeof(IAuditRecorder),
         typeof(IFlagEvaluator),
         typeof(HttpContext),
         typeof(IEndpointRouteBuilder),
         typeof(EndpointRouteBuilderExtensions)
      ];

      for (var i = 0; i < explicitTypes.Length; i++)
      {
         var loc = explicitTypes[i].Assembly.Location;

         if (!string.IsNullOrWhiteSpace(loc))
         {
            paths.Add(loc);
         }
      }

      var list = new List<MetadataReference>(paths.Count);

      foreach (var p in paths)
      {
         list.Add(MetadataReference.CreateFromFile(p));
      }

      return [.. list];
   }
}
