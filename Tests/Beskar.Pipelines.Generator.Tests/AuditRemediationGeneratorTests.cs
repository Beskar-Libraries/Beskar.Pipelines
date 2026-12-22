using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Beskar.Pipelines.Generator.Tests;

public sealed class AuditRemediationGeneratorTests
{
   [Test]
   public async Task HttpEndpointBindsCharIpAddressAndExplicitSpanParsableTypesCleanly()
   {
      const string source = """
         using System;
         using System.Diagnostics.CodeAnalysis;
         using System.Net;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public readonly record struct ExplicitCode(string Raw) : ISpanParsable<ExplicitCode>
         {
            static ExplicitCode ISpanParsable<ExplicitCode>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
               => new(s.ToString());

            static bool ISpanParsable<ExplicitCode>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out ExplicitCode result)
            {
               result = new(s.ToString());
               return !s.IsEmpty;
            }

            static ExplicitCode IParsable<ExplicitCode>.Parse(string s, IFormatProvider? provider)
               => new(s);

            static bool IParsable<ExplicitCode>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out ExplicitCode result)
            {
               result = new(s ?? string.Empty);
               return !string.IsNullOrEmpty(s);
            }
         }

         [HttpEndpoint("GET", "/bind/{grade}/{ip}/{code}")]
         public sealed record BindExplicitScalarsQuery(
            [property: FromRouteParam("grade")] char Grade,
            [property: FromRouteParam("ip")] IPAddress Ip,
            [property: FromRouteParam("code")] ExplicitCode Code)
            : IQuery<PipelineResult<string>>;

         public sealed class BindExplicitScalarsHandler : IQueryHandler<BindExplicitScalarsQuery, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(BindExplicitScalarsQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok($"{q.Grade}|{q.Ip}|{q.Code.Raw}"));
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var errors = comp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ToArray();

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(errors.Length).IsEqualTo(0);
   }

   [Test]
   public async Task NestedRequestInsideGenericOuterTypeRespectsContainingTypeAccessibility()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         internal sealed class InternalSecret;

         public static class Envelope<T>
         {
            public sealed record NestedQuery(int Value) : IQuery<PipelineResult<int>>;
         }

         internal sealed class NestedHandler : IQueryHandler<Envelope<InternalSecret>.NestedQuery, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(Envelope<InternalSecret>.NestedQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(q.Value));
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var errors = comp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ToArray();

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(errors.Length).IsEqualTo(0);
   }

   [Test]
   public async Task HttpEndpointSupportsRequiredMembersAndRejectsUnbindableRequiredAndInaccessibleSetters()
   {
      const string validSource = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [HttpEndpoint("GET", "/req/{id}")]
         public sealed class RequiredMemberQuery : IQuery<PipelineResult<int>>
         {
            public RequiredMemberQuery()
            {
            }

            public RequiredMemberQuery(int id)
            {
               Id = id;
            }

            [FromRouteParam("id")]
            public required int Id { get; init; }
         }

         public sealed class RequiredMemberHandler : IQueryHandler<RequiredMemberQuery, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(RequiredMemberQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(q.Id));
         }
         """;

      var (validComp, validResult) = RunAndCompile(validSource);
      var validErrors = validComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ToArray();

      await Assert.That(validResult.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(validErrors.Length).IsEqualTo(0);

      const string invalidSource = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public sealed record ComplexFilter(string Term);

         [HttpEndpoint("GET", "/bad-ctor")]
         public sealed record NonScalarCtorGetQuery(ComplexFilter Filter) : IQuery<PipelineResult<int>>;

         public sealed class NonScalarCtorGetHandler : IQueryHandler<NonScalarCtorGetQuery, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(NonScalarCtorGetQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(0));
         }

         [HttpEndpoint("POST", "/bad-form-setter")]
         public sealed class InaccessibleFormSetterCmd : ICommand<PipelineResult<int>>
         {
            [FromFormParam("name")]
            public string Name { get; private set; } = string.Empty;

            [FromRouteParam("id")]
            public int Id { get; init; }
         }

         public sealed class InaccessibleFormSetterHandler : ICommandHandler<InaccessibleFormSetterCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(InaccessibleFormSetterCmd c, PipelineContext ctx, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(0));
         }
         """;

      var (invalidComp, invalidResult) = RunAndCompile(invalidSource);
      var bp0007 = invalidResult.Diagnostics.Where(static d => d.Id == "BP0007").ToArray();
      var compileErrors = invalidComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ToArray();

      await Assert.That(bp0007.Length).IsGreaterThanOrEqualTo(2);
      await Assert.That(compileErrors.Length).IsEqualTo(0);
   }

   [Test]
   public async Task CustomStageConstraintsEnforceNewWithRequiredMembersNotNullAndGenericInterfaceArguments()
   {
      const string source = """
         using System;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public interface ITenantScoped<TKey>;

         [PipelineStage(150)]
         public sealed class NewConstraintStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
            where TRequest : new()
            where TResponse : notnull
         {
            public ValueTask<TResponse> ExecuteAsync<TNext>(TRequest req, PipelineContext ctx, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TRequest, TResponse>
               => next.InvokeAsync(req, ctx, ct);
         }

         [PipelineStage(160, RequiresInterface = typeof(ITenantScoped<Guid>))]
         public sealed class GuidTenantOnlyStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
            where TRequest : ITenantScoped<Guid>
         {
            public ValueTask<TResponse> ExecuteAsync<TNext>(TRequest req, PipelineContext ctx, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TRequest, TResponse>
               => next.InvokeAsync(req, ctx, ct);
         }

         public sealed class ReqWithRequired : IQuery<string?>
         {
            public required string Name { get; init; }
         }

         public sealed class ReqWithRequiredHandler : IQueryHandler<ReqWithRequired, string?>
         {
            public ValueTask<string?> HandleAsync(ReqWithRequired q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult<string?>(q.Name);
         }

         public sealed record StringTenantQuery : IQuery<PipelineResult<int>>, ITenantScoped<string>;

         public sealed class StringTenantHandler : IQueryHandler<StringTenantQuery, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(StringTenantQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var errors = comp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ToArray();
      var cs8714 = comp.GetDiagnostics().Where(static d => d.Id == "CS8714").ToArray();

      await Assert.That(result.Diagnostics.Length).IsEqualTo(1);
      await Assert.That(result.Diagnostics[0].Id).IsEqualTo("BP0004");
      await Assert.That(errors.Length).IsEqualTo(0);
      await Assert.That(cs8714.Length).IsEqualTo(0);
   }

   [Test]
   public async Task ObsoleteTypesCompileCleanlyAndSkippedCacheStageSuppressesBP0005AndCrossAssemblyDistributedEventsRegister()
   {
      const string sharedContractsSource = """
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;

         namespace SharedContracts;

         [DistributedEvent("widgets/archived")]
         public sealed record WidgetArchivedEvent(string WidgetId) : IEvent;
         """;

      var sharedRef = EmitAssemblyWithoutGenerator("SharedContractsOnly", sharedContractsSource);

      const string hostSource = """
         using System;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Beskar.Pipelines.Stages;

         namespace HostApp;

         [Obsolete("Deprecated command")]
         public sealed record LegacyCommand(int Id) : ICommand<PipelineResult<int>>;

         [Obsolete("Deprecated handler")]
         public sealed class LegacyHandler : ICommandHandler<LegacyCommand, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(LegacyCommand c, PipelineContext ctx, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(c.Id));
         }

         [CacheResponse(60)]
         [SkipPipelineStage(typeof(ResponseCacheStage<,>))]
         public sealed class SkippedCacheQuery : IQuery<PipelineResult<int>>
         {
            public int Filter { get; set; }
         }

         public sealed class SkippedCacheHandler : IQueryHandler<SkippedCacheQuery, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(SkippedCacheQuery q, PipelineContext ctx, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(q.Filter));
         }
         """;

      var (comp, result) = RunAndCompile(hostSource, [sharedRef]);
      var errorsOrObsolete = comp.GetDiagnostics()
         .Where(static d => d.Severity == DiagnosticSeverity.Error || d.Id is "CS0618" or "CS0612")
         .ToArray();
      var builderCode = GetGeneratedSource(result, "BeskarPipelines.Builder.g.cs");

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(errorsOrObsolete.Length).IsEqualTo(0);
      await Assert.That(builderCode.Contains("WidgetArchivedEvent", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task InternalsVisibleToConvenienceAliasUsesOverloadResolutionPriorityWithoutCS0121()
   {
      const string moduleASource = """
         using System.Runtime.CompilerServices;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         [assembly: InternalsVisibleTo("ModuleHostAlias")]

         namespace ModuleA;

         public sealed record CmdA(int X) : ICommand<PipelineResult<int>>;

         internal sealed class HandlerA : ICommandHandler<CmdA, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(CmdA c, PipelineContext ctx, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(c.X));
         }
         """;

      var modARef = EmitAssemblyWithGenerator("ModuleAForAlias", moduleASource, []);

      const string hostSource = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Beskar.Pipelines.DependencyInjection;
         using Microsoft.Extensions.DependencyInjection;

         namespace ModuleHostAlias;

         public sealed record CmdB(int X) : ICommand<PipelineResult<int>>;

         internal sealed class HandlerB : ICommandHandler<CmdB, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(CmdB c, PipelineContext ctx, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(c.X * 2));
         }

         public static class AliasCheck
         {
            public static void Register(IServiceCollection services)
            {
               services.AddBeskarPipelines().AddGeneratedPipelineHandlers();
            }
         }
         """;

      var (hostComp, hostResult) = RunAndCompile(hostSource, [modARef], assemblyName: "ModuleHostAlias");
      var errors = hostComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ToArray();

      await Assert.That(hostResult.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(errors.Length).IsEqualTo(0);
   }

   [Test]
   public async Task DistinctNamespaceTypesWithSameShortNameReportIndependentDiagnostics()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Alpha
         {
            [CacheResponse(30)]
            public sealed class UnkeyedQuery : IQuery<PipelineResult<int>>
            {
               public int A { get; set; }
            }

            public sealed class UnkeyedHandler : IQueryHandler<UnkeyedQuery, PipelineResult<int>>
            {
               public ValueTask<PipelineResult<int>> HandleAsync(UnkeyedQuery q, PipelineContext c, CancellationToken ct)
                  => ValueTask.FromResult(PipelineResult<int>.Ok(q.A));
            }
         }

         namespace Beta
         {
            [CacheResponse(30)]
            public sealed class UnkeyedQuery : IQuery<PipelineResult<int>>
            {
               public int B { get; set; }
            }

            public sealed class UnkeyedHandler : IQueryHandler<UnkeyedQuery, PipelineResult<int>>
            {
               public ValueTask<PipelineResult<int>> HandleAsync(UnkeyedQuery q, PipelineContext c, CancellationToken ct)
                  => ValueTask.FromResult(PipelineResult<int>.Ok(q.B));
            }
         }
         """;

      var (_, result) = RunAndCompile(source);
      var bp0005 = result.Diagnostics.Where(static d => d.Id == "BP0005").ToArray();

      await Assert.That(bp0005.Length).IsEqualTo(2);
   }

   private static (Compilation OutputCompilation, GeneratorRunResult RunResult) RunAndCompile(
      string source,
      ImmutableArray<MetadataReference> extraReferences = default,
      string assemblyName = "AuditRemediationGenTest")
   {
      var references = GetBaseReferences();

      if (!extraReferences.IsDefaultOrEmpty)
      {
         references = references.AddRange(extraReferences);
      }

      var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
      var compilation = CSharpCompilation.Create(
         assemblyName,
         [CSharpSyntaxTree.ParseText(source, parseOptions)],
         references,
         new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable));

      var driver = CSharpGeneratorDriver.Create(
         generators: [new PipelineGenerator().AsSourceGenerator()],
         parseOptions: parseOptions);

      driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out _);
      return (outputCompilation, driver.RunGenerators(compilation).GetRunResult().Results[0]);
   }

   private static MetadataReference EmitAssemblyWithoutGenerator(string assemblyName, string source)
   {
      var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
      var compilation = CSharpCompilation.Create(
         assemblyName,
         [CSharpSyntaxTree.ParseText(source, parseOptions)],
         GetBaseReferences(),
         new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable));

      using var ms = new MemoryStream();
      var emit = compilation.Emit(ms);

      if (!emit.Success)
      {
         throw new InvalidOperationException(string.Join(Environment.NewLine, emit.Diagnostics));
      }

      return MetadataReference.CreateFromImage(ms.ToArray());
   }

   private static MetadataReference EmitAssemblyWithGenerator(
      string assemblyName,
      string source,
      ImmutableArray<MetadataReference> extraReferences)
   {
      var (outputCompilation, _) = RunAndCompile(source, extraReferences, assemblyName);

      using var ms = new MemoryStream();
      var emit = outputCompilation.Emit(ms);

      if (!emit.Success)
      {
         throw new InvalidOperationException(string.Join(Environment.NewLine, emit.Diagnostics));
      }

      return MetadataReference.CreateFromImage(ms.ToArray());
   }

   private static ImmutableArray<MetadataReference> GetBaseReferences()
   {
      var refs = new List<MetadataReference>();
      var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

      var tpa = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");

      if (!string.IsNullOrEmpty(tpa))
      {
         foreach (var path in tpa.Split(Path.PathSeparator))
         {
            if (File.Exists(path)
               && !Path.GetFileName(path).Equals("Beskar.Pipelines.Generator.dll", StringComparison.OrdinalIgnoreCase)
               && seen.Add(path))
            {
               refs.Add(MetadataReference.CreateFromFile(path));
            }
         }
      }

      return [.. refs];
   }

   private static string GetGeneratedSource(GeneratorRunResult result, string hintName)
      => result.GeneratedSources.Single(s => s.HintName.Equals(hintName, StringComparison.Ordinal)).SourceText.ToString();
}
