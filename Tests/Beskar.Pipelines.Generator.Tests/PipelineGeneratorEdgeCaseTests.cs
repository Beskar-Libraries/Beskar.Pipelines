using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Beskar.Pipelines.Generator.Tests;

public sealed class PipelineGeneratorEdgeCaseTests
{
   [Test]
   public async Task PipelineModuleAttributeSanitizesLeadingDigitsAndPunctuationAndFallsBackWhenBlank()
   {
      const string customSource = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         [assembly: PipelineModule("123-my.mod!")]

         namespace Sample;

         [HttpEndpoint("GET", "/ping")]
         public sealed record PingQ : IQuery<PipelineResult<int>>;

         public sealed class PingH : IQueryHandler<PingQ, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(PingQ q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }
         """;

      var (customComp, customResult) = RunAndCompile(customSource);
      var customFiles = GetGeneratedMap(customResult);

      await Assert.That(customResult.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(customFiles["BeskarPipelines.Builder.g.cs"].Contains("Add_123MyModPipelineHandlers", StringComparison.Ordinal)).IsTrue();
      await Assert.That(customFiles["BeskarPipelines.AspNetCore.g.cs"].Contains("Map_123MyModPipelineEndpoints", StringComparison.Ordinal)).IsTrue();
      await Assert.That(customComp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();

      const string blankSource = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         [assembly: PipelineModule("   ")]

         namespace Sample;

         public sealed record BlankQ : IQuery<int>;

         public sealed class BlankH : IQueryHandler<BlankQ, int>
         {
            public ValueTask<int> HandleAsync(BlankQ q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(1);
         }
         """;

      var (blankComp, blankResult) = RunAndCompile(blankSource);
      var blankFiles = GetGeneratedMap(blankResult);

      await Assert.That(blankResult.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(blankFiles["BeskarPipelines.Builder.g.cs"].Contains("AddGeneratorTestAssemblyPipelineHandlers", StringComparison.Ordinal)).IsTrue();
      await Assert.That(blankComp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
   }

   [Test]
   public async Task HandlerLifetimeAttributesEmitExactServiceRegistrationMethods()
   {
      const string source = """
         using System.Collections.Generic;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Microsoft.Extensions.DependencyInjection;

         namespace Sample;

         public sealed record TransientCmd : ICommand<int>;
         public sealed record SingletonCmd : ICommand<int>;
         public sealed record ScopedStreamQ : IStreamQuery<int>;

         [PipelineHandler(ServiceLifetime.Transient)]
         public sealed class TransientHandler : ICommandHandler<TransientCmd, int>
         {
            public ValueTask<int> HandleAsync(TransientCmd r, PipelineContext c, CancellationToken ct) => ValueTask.FromResult(1);
         }

         [PipelineHandler(ServiceLifetime.Singleton)]
         public sealed class SingletonHandler : ICommandHandler<SingletonCmd, int>
         {
            public ValueTask<int> HandleAsync(SingletonCmd r, PipelineContext c, CancellationToken ct) => ValueTask.FromResult(2);
         }

         [PipelineHandler(ServiceLifetime.Scoped)]
         public sealed class ScopedStreamHandler : IStreamQueryHandler<ScopedStreamQ, int>
         {
            public async IAsyncEnumerable<int> HandleAsync(ScopedStreamQ q, PipelineContext c, CancellationToken ct) { yield return 1; await Task.CompletedTask; }
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var files = GetGeneratedMap(result);
      var builderCode = files["BeskarPipelines.Builder.g.cs"];
      var dispatchCode = files["BeskarPipelines.Dispatch.g.cs"];

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(builderCode.Contains("TryAddTransient<global::Sample.TransientHandler>()", StringComparison.Ordinal)).IsTrue();
      await Assert.That(builderCode.Contains("TryAddSingleton<global::Sample.SingletonHandler>()", StringComparison.Ordinal)).IsTrue();
      await Assert.That(builderCode.Contains("TryAddScoped<global::Sample.ScopedStreamHandler>()", StringComparison.Ordinal)).IsTrue();
      await Assert.That(dispatchCode.Contains("global::Sample.SingletonHandler handler", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task StageFilteringHandlesExcludedPipelinesSkipStageAllowAnonymousAndEqualOrderTieBreak()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Beskar.Pipelines.Stages;

         namespace Sample;

         [PipelineStage(150, ExcludedPipelines = ["public"])]
         public sealed class ZetaStage<TReq, TRes> : IPipelineStage<TReq, TRes>
         {
            public ValueTask<TRes> ExecuteAsync<TNext>(TReq req, PipelineContext ctx, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TReq, TRes>
               => next.InvokeAsync(req, ctx, ct);
         }

         [PipelineStage(150)]
         public sealed class AlphaStage<TReq, TRes> : IPipelineStage<TReq, TRes>
         {
            public ValueTask<TRes> ExecuteAsync<TNext>(TReq req, PipelineContext ctx, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TReq, TRes>
               => next.InvokeAsync(req, ctx, ct);
         }

         [Pipeline("public")]
         [Authorize]
         [AllowAnonymous]
         [SkipPipelineStage(typeof(CorrelationStage<,>))]
         public sealed record PublicSkippedCmd : ICommand<PipelineResult<int>>;

         public sealed class PublicSkippedHandler : ICommandHandler<PublicSkippedCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(PublicSkippedCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }

         public sealed record DefaultCmd : ICommand<PipelineResult<int>>;

         public sealed class DefaultHandler : ICommandHandler<DefaultCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(DefaultCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(2));
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var dispatchCode = GetGeneratedMap(result)["BeskarPipelines.Dispatch.g.cs"];

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();

      var alphaIndex = dispatchCode.IndexOf("AlphaStage<global::Sample.DefaultCmd", StringComparison.Ordinal);
      var zetaIndex = dispatchCode.IndexOf("ZetaStage<global::Sample.DefaultCmd", StringComparison.Ordinal);

      await Assert.That(alphaIndex).IsGreaterThan(-1);
      await Assert.That(zetaIndex).IsGreaterThan(alphaIndex);
      await Assert.That(dispatchCode.Contains("ZetaStage<global::Sample.PublicSkippedCmd", StringComparison.Ordinal)).IsFalse();
      await Assert.That(dispatchCode.Contains("CorrelationStage<global::Sample.PublicSkippedCmd", StringComparison.Ordinal)).IsFalse();
      await Assert.That(dispatchCode.Contains("AuthorizationStage<global::Sample.PublicSkippedCmd", StringComparison.Ordinal)).IsFalse();
   }

   [Test]
   public async Task AllTenHttpScalarTypesNullablesEnumsPipeModesAndUnitResultCompileCleanly()
   {
      const string source = """
         using System;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Enums;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public enum ModeKind { Fast = 1, Slow = 2 }

         [HttpEndpoint("GET", "/all/{id}/{n}/{big}/{flag}")]
         public sealed record AllScalarsQuery(
            [property: FromRouteParam("id")] Guid Id,
            [property: FromRouteParam("n")] int Number,
            [property: FromRouteParam("big")] long BigNumber,
            [property: FromRouteParam("flag")] bool Flag,
            [property: FromQueryParam("dbl")] double? DoubleVal,
            [property: FromQueryParam("dec")] decimal? DecimalVal,
            [property: FromQueryParam("dto")] DateTimeOffset? Timestamp,
            [property: FromQueryParam("d")] DateOnly? Date,
            [property: FromQueryParam("t")] TimeOnly? Time,
            [property: FromQueryParam("m")] ModeKind? Mode,
            [property: FromHeaderParam("X-Tag")] string Tag,
            [property: FromCookieParam("ck")] string? CookieVal)
            : IQuery<PipelineResult<string>>;

         public sealed class AllScalarsHandler : IQueryHandler<AllScalarsQuery, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(AllScalarsQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok(q.Tag));
         }

         [HttpEndpoint("DELETE", "/items/{id}", BodyMode = HttpBodyMode.None, SuccessStatusCode = 204)]
         public sealed record DeleteItemCmd([property: FromRouteParam("id")] int Id)
            : ICommand<PipelineResult<PipelineUnit>>;

         public sealed class DeleteItemHandler : ICommandHandler<DeleteItemCmd, PipelineResult<PipelineUnit>>
         {
            public ValueTask<PipelineResult<PipelineUnit>> HandleAsync(DeleteItemCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineUnit.Ok);
         }

         [HttpEndpoint("GET", "/download/{name}", ResponseMode = HttpResponseMode.Pipe)]
         public sealed record DownloadPipeQuery([property: FromRouteParam("name")] string Name)
            : IQuery<PipelineResult<PipelineUnit>>;

         public sealed class DownloadPipeHandler : IQueryHandler<DownloadPipeQuery, PipelineResult<PipelineUnit>>
         {
            public ValueTask<PipelineResult<PipelineUnit>> HandleAsync(DownloadPipeQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineUnit.Ok);
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var endpointCode = GetGeneratedMap(result)["BeskarPipelines.AspNetCore.g.cs"];

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(endpointCode.Contains("TryParseGuid", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("TryParseInt32", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("TryParseInt64", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("TryParseBoolean", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("TryParseDouble", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("TryParseDecimal", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("TryParseDateTimeOffset", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("TryParseDateOnly", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("TryParseTimeOnly", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("TryParseEnum", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("WritePipelineUnitResultAsync", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task EscapedMetadataStringsMultiEventHandlersAndOrphanDistributedEventCompileCleanly()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [Authorize(Roles = ["role\"quoted", "role\\slash"])]
         [RateLimit("bucket\"1", 10, 60)]
         public sealed record EscapedCmd : ICommand<PipelineResult<int>>;

         public sealed class EscapedHandler : ICommandHandler<EscapedCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(EscapedCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }

         public sealed record MultiEvt(int Id) : IEvent;

         public sealed class MultiEvtHandlerA : IEventHandler<MultiEvt>
         {
            public ValueTask HandleAsync(MultiEvt e, PipelineContext c, CancellationToken ct) => ValueTask.CompletedTask;
         }

         public sealed class MultiEvtHandlerB : IEventHandler<MultiEvt>
         {
            public ValueTask HandleAsync(MultiEvt e, PipelineContext c, CancellationToken ct) => ValueTask.CompletedTask;
         }

         [DistributedEvent("events/orphan\\v1")]
         public sealed record OrphanDistributedEvt(int Id) : IEvent;
         """;

      var (comp, result) = RunAndCompile(source);
      var dispatchCode = GetGeneratedMap(result)["BeskarPipelines.Dispatch.g.cs"];

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(dispatchCode.Contains("MultiEvtHandlerA", StringComparison.Ordinal)).IsTrue();
      await Assert.That(dispatchCode.Contains("MultiEvtHandlerB", StringComparison.Ordinal)).IsTrue();
      await Assert.That(dispatchCode.Contains("OrphanDistributedEvt", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task AddingAuthorizeAttributeInvalidatesIncrementalCacheAndUpdatesGeneratedDispatch()
   {
      const string v1 = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public sealed record ToggleCmd(int X) : ICommand<PipelineResult<int>>;

         public sealed class ToggleHandler : ICommandHandler<ToggleCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(ToggleCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(r.X));
         }
         """;

      const string v2 = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [Authorize(Roles = ["admin"])]
         public sealed record ToggleCmd(int X) : ICommand<PipelineResult<int>>;

         public sealed class ToggleHandler : ICommandHandler<ToggleCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(ToggleCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(r.X));
         }
         """;

      var comp1 = GeneratorTestHarness.CreateCompilation(v1);
      var (driver1, run1) = GeneratorTestHarness.Run(comp1);
      var dispatch1 = GetGeneratedMap(run1)["BeskarPipelines.Dispatch.g.cs"];

      var tree2 = CSharpSyntaxTree.ParseText(v2, new CSharpParseOptions(LanguageVersion.Preview));
      var comp2 = comp1.ReplaceSyntaxTree(comp1.SyntaxTrees[0], tree2);
      var driver2 = driver1.RunGenerators(comp2);
      var run2 = driver2.GetRunResult();
      var dispatch2 = GetGeneratedMap(run2)["BeskarPipelines.Dispatch.g.cs"];

      var reason = run2.Results[0].TrackedSteps["AssemblyModel"][0].Outputs[0].Reason;

      await Assert.That(dispatch1.Contains("AuthorizationStage", StringComparison.Ordinal)).IsFalse();
      await Assert.That(dispatch2.Contains("AuthorizationStage", StringComparison.Ordinal)).IsTrue();
      await Assert.That(reason).IsEqualTo(IncrementalStepRunReason.Modified);
   }

   [Test]
   public async Task AdditionalStageContractsAndDuplicateQueryHandlerEmitExpectedDiagnostics()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [RateLimit("rl", 5, 60)]
         [Idempotent(60)]
         [ConcurrencyLimit("cl", 2)]
         [PipelineTimeout(100)]
         [PipelineRetry(2, 10)]
         public sealed record RawAllStagesCmd : ICommand<int>;

         public sealed class RawAllStagesHandler : ICommandHandler<RawAllStagesCmd, int>
         {
            public ValueTask<int> HandleAsync(RawAllStagesCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(1);
         }

         public sealed record DupQuery : IQuery<int>;

         public sealed class DupQueryHandlerA : IQueryHandler<DupQuery, int>
         {
            public ValueTask<int> HandleAsync(DupQuery q, PipelineContext c, CancellationToken ct) => ValueTask.FromResult(1);
         }

         public sealed class DupQueryHandlerB : IQueryHandler<DupQuery, int>
         {
            public ValueTask<int> HandleAsync(DupQuery q, PipelineContext c, CancellationToken ct) => ValueTask.FromResult(2);
         }
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));

      await Assert.That(result.Diagnostics.Count(static d => d.Id == "BP0001")).IsEqualTo(1);
      await Assert.That(result.Diagnostics.Count(static d => d.Id == "BP0004")).IsGreaterThanOrEqualTo(5);
   }

   [Test]
   public async Task GeneratorEscapesUnicodeLineTerminatorsAndNullCharsInGeneratedLiterals()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [RateLimit("b\0\t\u0085\u2028\u2029\"\\", 5, 60)]
         public sealed record TrickyBucketCmd : ICommand<PipelineResult<int>>;

         public sealed class TrickyBucketHandler : ICommandHandler<TrickyBucketCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(TrickyBucketCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }
         """;

      var (updated, result) = RunAndCompile(source);
      var dispatch = GetGeneratedMap(result)["BeskarPipelines.Dispatch.g.cs"];

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(updated.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(dispatch.Contains("""\0\t\u0085\u2028\u2029\"\\""", StringComparison.Ordinal)).IsTrue();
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
