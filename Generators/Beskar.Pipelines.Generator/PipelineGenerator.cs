using Microsoft.CodeAnalysis;

namespace Beskar.Pipelines.Generator;

/// <summary>
/// Incremental Roslyn source generator emitting compile-time struct-continuation dispatch extensions, zero-reflection DI wiring, and declarative HTTP endpoints.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed partial class PipelineGenerator : IIncrementalGenerator
{
   /// <summary>Name emitted in generated code headers.</summary>
   public const string GeneratorName = "Beskar.Pipelines.Generator";

   /// <summary>Version emitted in generated code headers.</summary>
   public const string GeneratorVersion = "11.0.0";

   /// <inheritdoc />
   public void Initialize(IncrementalGeneratorInitializationContext context)
   {
      var discovered = context.SyntaxProvider
         .CreateSyntaxProvider(
            predicate: static (node, _) => IsCandidateNode(node),
            transform: static (ctx, ct) => TransformCandidate(ctx, ct))
         .Where(static item => item.HasValue)
         .Select(static (item, _) => item!.Value)
         .Collect();

      var compilationInfo = context.CompilationProvider
         .Select(static (compilation, ct) => DiscoverCompilationInfo(compilation, ct));

      var assemblyModel = discovered
         .Combine(compilationInfo)
         .Select(static (pair, ct) => BuildAssemblySpec(pair.Left, pair.Right, ct))
         .WithTrackingName("AssemblyModel");

      context.RegisterSourceOutput(assemblyModel, static (spc, maybeSpec) => Render(spc, maybeSpec));
   }

   internal static string EscapeString(string value)
      => value
         .Replace("\\", "\\\\")
         .Replace("\"", "\\\"")
         .Replace("\r", "\\r")
         .Replace("\n", "\\n");
}
