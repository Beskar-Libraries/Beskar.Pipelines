using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Beskar.Pipelines.Generator.Tests;

public sealed class PipelineGeneratorMatrixTests
{
   [Test]
   [Arguments("Orders", "Orders")]
   [Arguments("my-orders", "MyOrders")]
   [Arguments("my.orders.v2", "MyOrdersV2")]
   [Arguments("123module", "_123module")]
   [Arguments("99-api_core!", "_99ApiCore")]
   [Arguments("orders_billing", "OrdersBilling")]
   [Arguments("   ", "GeneratorTestAssembly")]
   [Arguments("!!!", "GeneratorTestAssembly")]
   [Arguments("a", "A")]
   [Arguments("BillingModule", "BillingModule")]
   public async Task PipelineModuleNameSanitizesToValidCSharpIdentifierPrefix(string rawModule, string expectedPrefix)
   {
      var source = $$"""
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         [assembly: PipelineModule("{{rawModule}}")]

         namespace Sample;

         public sealed record ModQ : IQuery<int>;

         public sealed class ModH : IQueryHandler<ModQ, int>
         {
            public ValueTask<int> HandleAsync(ModQ q, PipelineContext c, CancellationToken ct) => ValueTask.FromResult(1);
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var builder = GetGeneratedMap(result)["BeskarPipelines.Builder.g.cs"];

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(builder.Contains($"Add{expectedPrefix}PipelineHandlers", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   [MatrixDataSource]
   public async Task HttpEndpointMethodBodyAndResponseModeMatrixCompilesCleanly(
      [Matrix("GET", "POST", "PUT", "PATCH", "DELETE")] string httpMethod,
      [Matrix("HttpBodyMode.None", "HttpBodyMode.Pipe")] string bodyMode,
      [Matrix("HttpResponseMode.Json", "HttpResponseMode.Pipe")] string responseMode)
   {
      var responseType = responseMode == "HttpResponseMode.Pipe" ? "PipelineResult<PipelineUnit>" : "PipelineResult<int>";
      var returnExpr = responseMode == "HttpResponseMode.Pipe" ? "PipelineUnit.Ok" : "PipelineResult<int>.Ok(1)";

      var source = $$"""
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Enums;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [HttpEndpoint("{{httpMethod}}", "/m/{id}", BodyMode = {{bodyMode}}, ResponseMode = {{responseMode}})]
         public sealed record MatrixCmd([property: FromRouteParam("id")] int Id) : ICommand<{{responseType}}>;

         public sealed class MatrixHandler : ICommandHandler<MatrixCmd, {{responseType}}>
         {
            public ValueTask<{{responseType}}> HandleAsync(MatrixCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult({{returnExpr}});
         }
         """;

      var (comp, result) = RunAndCompile(source);

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
   }

   [Test]
   [MatrixDataSource]
   public async Task HttpScalarAndNullableTypesAcrossAllBindingSourcesCompileCleanly(
      [Matrix("int", "int?", "long", "long?", "bool", "bool?", "Guid", "Guid?", "double", "double?", "decimal", "decimal?", "DateTimeOffset", "DateTimeOffset?", "DateOnly", "DateOnly?", "TimeOnly", "TimeOnly?", "string", "string?")] string clrType,
      [Matrix("FromQueryParam", "FromHeaderParam", "FromCookieParam")] string sourceAttr)
   {
      var source = $$"""
         using System;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [HttpEndpoint("GET", "/scalar")]
         public sealed record ScalarQ([property: {{sourceAttr}}("p")] {{clrType}} Value) : IQuery<PipelineResult<int>>;

         public sealed class ScalarH : IQueryHandler<ScalarQ, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(ScalarQ q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }
         """;

      var (comp, result) = RunAndCompile(source);

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
   }

   [Test]
   [Arguments("public sealed record Req(int X) : ICommand<PipelineResult<int>>;", "ICommandHandler<Req, PipelineResult<int>>")]
   [Arguments("public readonly record struct Req(int X) : ICommand<PipelineResult<int>>;", "ICommandHandler<Req, PipelineResult<int>>")]
   [Arguments("public sealed class Req : ICommand<PipelineResult<int>> { public int X { get; init; } }", "ICommandHandler<Req, PipelineResult<int>>")]
   [Arguments("internal sealed record Req(int X) : IQuery<PipelineResult<int>>;", "IQueryHandler<Req, PipelineResult<int>>")]
   [Arguments("public readonly record struct Req(int X) : IQuery<int>;", "IQueryHandler<Req, int>")]
   public async Task RequestTypeShapesRecordStructClassAndInternalCompileCleanly(string requestDecl, string handlerInterface)
   {
      var isRawInt = handlerInterface.EndsWith("int>", StringComparison.Ordinal) && !handlerInterface.Contains("PipelineResult", StringComparison.Ordinal);
      var retType = isRawInt ? "int" : "PipelineResult<int>";
      var retExpr = isRawInt ? "1" : "PipelineResult<int>.Ok(1)";

      var source = $$"""
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         {{requestDecl}}

         internal sealed class ReqHandler : {{handlerInterface}}
         {
            public ValueTask<{{retType}}> HandleAsync(Req r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult({{retExpr}});
         }
         """;

      var (comp, result) = RunAndCompile(source);

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
   }

   [Test]
   [Arguments("[Authorize]")]
   [Arguments("[RateLimit(\"b\", 5, 60)]")]
   [Arguments("[Idempotent(60)]")]
   [Arguments("[ConcurrencyLimit(\"c\", 2)]")]
   [Arguments("[PipelineTimeout(100)]")]
   [Arguments("[PipelineRetry(2, 10)]")]
   [Arguments("[FeatureGate(\"f\")]")]
   public async Task ConditionalFailureFactoryStageAttributeOnRawResponseEmitsBP0004(string attrLine)
   {
      var source = $$"""
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Beskar.Pipelines.FeatureFlags.Attributes;

         namespace Sample;

         {{attrLine}}
         public sealed record RawReq : ICommand<int>;

         public sealed class RawH : ICommandHandler<RawReq, int>
         {
            public ValueTask<int> HandleAsync(RawReq r, PipelineContext c, CancellationToken ct) => ValueTask.FromResult(1);
         }
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));
      await Assert.That(result.Diagnostics.Any(static d => d.Id == "BP0004")).IsTrue();
   }

   [Test]
   [Arguments("[PipelineStage(50)] public sealed class Bad0;")]
   [Arguments("[PipelineStage(50)] public sealed class Bad1<T>;")]
   [Arguments("[PipelineStage(50)] public sealed class Bad3<A, B, C>;")]
   [Arguments("[PipelineStage(50)] public abstract class BadAbs<A, B>;")]
   public async Task InvalidPipelineStageVariationsEmitBP0002(string stageDecl)
   {
      var source = $$"""
         using Beskar.Pipelines.Contracts.Attributes;

         namespace Sample;

         {{stageDecl}}
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));
      await Assert.That(result.Diagnostics.Any(static d => d.Id == "BP0002")).IsTrue();
   }

   [Test]
   [Arguments("public abstract class H : IQueryHandler<Q, int> { public abstract ValueTask<int> HandleAsync(Q q, PipelineContext c, CancellationToken ct); }")]
   [Arguments("public sealed class H<T> : IQueryHandler<Q, int> { public ValueTask<int> HandleAsync(Q q, PipelineContext c, CancellationToken ct) => ValueTask.FromResult(1); }")]
   public async Task InvalidQueryHandlerDeclarationsEmitBP0003(string handlerDecl)
   {
      var source = $$"""
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public sealed record Q : IQuery<int>;
         {{handlerDecl}}
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));
      await Assert.That(result.Diagnostics.Any(static d => d.Id == "BP0003")).IsTrue();
   }

   [Test]
   public async Task InitOnlyGetPocoAndMutablePostPocoWithRouteAndQueryParamsCompileCleanly()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [HttpEndpoint("GET", "/poco/{id}")]
         public sealed class GetPocoQuery : IQuery<PipelineResult<string>>
         {
            [FromRouteParam("id")]
            public int Id { get; init; }

            [FromQueryParam("tag")]
            public string? Tag { get; init; }
         }

         public sealed class GetPocoHandler : IQueryHandler<GetPocoQuery, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(GetPocoQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok(q.Tag ?? string.Empty));
         }

         [HttpEndpoint("POST", "/poco/{id}", SuccessStatusCode = 201)]
         public sealed class CreatePocoCmd : ICommand<PipelineResult<string>>
         {
            [FromRouteParam("id")]
            public int Id { get; set; }

            [FromQueryParam("tag")]
            public string? Tag { get; set; }

            public string Name { get; set; } = string.Empty;
         }

         public sealed class CreatePocoHandler : ICommandHandler<CreatePocoCmd, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(CreatePocoCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok(r.Name));
         }
         """;

      var (comp, result) = RunAndCompile(source);

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
   }

   private static (CSharpCompilation Updated, GeneratorDriverRunResult Result) RunAndCompile(string source)
   {
      var compilation = GeneratorTestHarness.CreateCompilation(source);
      var generator = new PipelineGenerator().AsSourceGenerator();
      GeneratorDriver driver = CSharpGeneratorDriver.Create(
         [generator],
         parseOptions: new CSharpParseOptions(LanguageVersion.Preview));

      driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
      return ((CSharpCompilation)updated, driver.GetRunResult());
   }

   private static Dictionary<string, string> GetGeneratedMap(GeneratorDriverRunResult result)
      => result.GeneratedTrees.ToDictionary(
         static t => Path.GetFileName(t.FilePath),
         static t => t.GetText().ToString(),
         StringComparer.Ordinal);
}
