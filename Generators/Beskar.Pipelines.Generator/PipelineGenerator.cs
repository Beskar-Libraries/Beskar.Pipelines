using System.Text;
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
   public const string GeneratorVersion = "11.0.4";

   /// <inheritdoc />
   public void Initialize(IncrementalGeneratorInitializationContext context)
   {
      var discovered = context.SyntaxProvider
         .CreateSyntaxProvider(
            predicate: static (node, _) => IsCandidateNode(node),
            transform: static (ctx, ct) => TransformCandidate(ctx, ct))
         .Where(static item => item.HasValue)
         .Select(static (item, _) => item!.Value);

      var discoveredCode = discovered
         .Select(static (item, _) => item.Code)
         .Collect();

      var compilationInfo = context.CompilationProvider
         .Select(static (compilation, ct) => DiscoverCompilationInfo(compilation, ct));

      var compilationCodeInfo = compilationInfo
         .Select(static (info, _) => info.Code);

      var assemblyModel = discoveredCode
         .Combine(compilationCodeInfo)
         .Select(static (pair, ct) => BuildAssemblySpec(pair.Left, pair.Right, ct))
         .WithTrackingName("AssemblyModel");

      var diagnosticsModel = discovered
         .Collect()
         .Combine(compilationInfo)
         .Select(static (pair, ct) => BuildDiagnostics(pair.Left, pair.Right, ct));

      context.RegisterSourceOutput(assemblyModel, static (spc, spec) => RenderSources(spc, spec));
      context.RegisterSourceOutput(diagnosticsModel, static (spc, diagnostics) => RenderDiagnostics(spc, diagnostics));
   }

   internal static string EscapeString(string value)
   {
      if (string.IsNullOrEmpty(value))
      {
         return value;
      }

      var needsEscape = false;

      for (var i = 0; i < value.Length; i++)
      {
         if (NeedsEscape(value[i]))
         {
            needsEscape = true;
            break;
         }
      }

      if (!needsEscape)
      {
         return value;
      }

      var sb = new StringBuilder(value.Length + 8);

      for (var i = 0; i < value.Length; i++)
      {
         var ch = value[i];

         switch (ch)
         {
            case '\\':
               sb.Append("\\\\");
               break;
            case '"':
               sb.Append("\\\"");
               break;
            case '\0':
               sb.Append("\\0");
               break;
            case '\r':
               sb.Append("\\r");
               break;
            case '\n':
               sb.Append("\\n");
               break;
            case '\t':
               sb.Append("\\t");
               break;
            case '\u0085':
               sb.Append("\\u0085");
               break;
            case '\u2028':
               sb.Append("\\u2028");
               break;
            case '\u2029':
               sb.Append("\\u2029");
               break;
            default:
               sb.Append(ch);
               break;
         }
      }

      return sb.ToString();
   }

   private static bool NeedsEscape(char ch)
      => ch is '\\' or '"' or '\0' or '\r' or '\n' or '\t' or '\u0085' or '\u2028' or '\u2029';
}
