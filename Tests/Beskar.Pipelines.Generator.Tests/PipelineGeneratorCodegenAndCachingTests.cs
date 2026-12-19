using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Beskar.Pipelines.Generator.Tests;

public sealed class PipelineGeneratorCodegenAndCachingTests
{
   [Test]
   public async Task EmitsDispatchBuilderAndHttpEndpointsWithAdapterStageDiscovery()
   {
      const string source = """
         using System;
         using System.Collections.Generic;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Audit.Attributes;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Enums;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Beskar.Pipelines.FeatureFlags.Attributes;

         namespace Sample;

         public enum Priority { Low = 1, High = 2 }

         [Authorize(Roles = ["admin"])]
         [FeatureGate("orders.v2")]
         [Audited("orders.create")]
         [HttpEndpoint("POST", "/api/orders/{id}", SuccessStatusCode = 201)]
         public sealed record CreateOrderCmd(
            [property: FromRouteParam("id")] Guid Id,
            [property: FromQueryParam("priority")] Priority Priority,
            [property: FromHeaderParam("X-Client")] string? Client,
            [property: FromCookieParam("pref")] string? Pref,
            decimal Amount)
            : ICommand<PipelineResult<string>>;

         public sealed class CreateOrderHandler : ICommandHandler<CreateOrderCmd, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(CreateOrderCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok(r.Id.ToString()));
         }

         [HttpEndpoint("PUT", "/api/blob/{name}", BodyMode = HttpBodyMode.Pipe)]
         public sealed record UploadCmd([property: FromRouteParam("name")] string Name)
            : ICommand<PipelineResult<long>>;

         public sealed class UploadHandler : ICommandHandler<UploadCmd, PipelineResult<long>>
         {
            public ValueTask<PipelineResult<long>> HandleAsync(UploadCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<long>.Ok(0));
         }

         [HttpEndpoint("GET", "/api/ticks/{n}", SseEventName = "tick")]
         public sealed record TickStream([property: FromRouteParam("n")] int Count) : IStreamQuery<int>;

         public sealed class TickStreamHandler : IStreamQueryHandler<TickStream, int>
         {
            public async IAsyncEnumerable<int> HandleAsync(TickStream q, PipelineContext c, CancellationToken ct)
            {
               yield return q.Count;
               await Task.CompletedTask;
            }
         }

         [DistributedEvent("orders/created")]
         public sealed record OrderEvt(Guid Id) : IEvent;
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));
      var sources = result.GeneratedTrees.ToDictionary(static t => Path.GetFileName(t.FilePath), static t => t.GetText().ToString(), StringComparer.Ordinal);

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(sources.ContainsKey("BeskarPipelines.Dispatch.g.cs")).IsTrue();
      await Assert.That(sources.ContainsKey("BeskarPipelines.Builder.g.cs")).IsTrue();
      await Assert.That(sources.ContainsKey("BeskarPipelines.AspNetCore.g.cs")).IsTrue();

      var dispatchCode = sources["BeskarPipelines.Dispatch.g.cs"];
      await Assert.That(dispatchCode.Contains("FeatureGateStage", StringComparison.Ordinal)).IsTrue();
      await Assert.That(dispatchCode.Contains("AuditStage", StringComparison.Ordinal)).IsTrue();
      await Assert.That(dispatchCode.Contains("AuthorizationStage", StringComparison.Ordinal)).IsTrue();
      await Assert.That(dispatchCode.Contains("orders/created", StringComparison.Ordinal)).IsTrue();

      var endpointCode = sources["BeskarPipelines.AspNetCore.g.cs"];
      await Assert.That(endpointCode.Contains("MapGeneratedPipelineEndpoints", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("TryParseGuid", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("TryParseEnum", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("WriteServerSentEventsAsync", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task RawPipelineOmitsDefaultGlobalStagesAndSkipsAspNetEndpointsWhenAdapterAbsent()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [RawPipeline]
         public sealed record RawPing : IQuery<int>;

         public sealed class RawPingHandler : IQueryHandler<RawPing, int>
         {
            public ValueTask<int> HandleAsync(RawPing q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(1);
         }
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source, includeAspNetCore: false));
      var sources = result.GeneratedTrees.ToDictionary(static t => Path.GetFileName(t.FilePath), static t => t.GetText().ToString(), StringComparer.Ordinal);

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(sources.ContainsKey("BeskarPipelines.AspNetCore.g.cs")).IsFalse();

      var dispatchCode = sources["BeskarPipelines.Dispatch.g.cs"];
      await Assert.That(dispatchCode.Contains("CorrelationStage", StringComparison.Ordinal)).IsFalse();
      await Assert.That(dispatchCode.Contains("LanguageResolutionStage", StringComparison.Ordinal)).IsFalse();
      await Assert.That(dispatchCode.Contains("MetricsStage", StringComparison.Ordinal)).IsFalse();
   }

   [Test]
   public async Task EditingCommentsAndHandlerMethodBodiesHitsIncrementalCache()
   {
      const string sourceV1 = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [Authorize]
         public sealed record PingCmd(int X) : ICommand<PipelineResult<int>>;

         public sealed class PingHandler : ICommandHandler<PingCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(PingCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(r.X + 1));
         }
         """;

      const string sourceV2 = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [Authorize]
         public sealed record PingCmd(int X) : ICommand<PipelineResult<int>>;

         public sealed class PingHandler : ICommandHandler<PingCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(PingCmd r, PipelineContext c, CancellationToken ct)
            {
               var doubled = r.X * 2;
               return ValueTask.FromResult(PipelineResult<int>.Ok(doubled + 42));
            }
         }
         """;

      var compilation1 = GeneratorTestHarness.CreateCompilation(sourceV1);
      var (driver1, run1) = GeneratorTestHarness.Run(compilation1);

      var tree2 = CSharpSyntaxTree.ParseText(sourceV2, new CSharpParseOptions(LanguageVersion.Preview));
      var compilation2 = compilation1.ReplaceSyntaxTree(compilation1.SyntaxTrees[0], tree2);

      var driver2 = driver1.RunGenerators(compilation2);
      var run2 = driver2.GetRunResult();
      var genResult = run2.Results[0];

      await Assert.That(run1.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(run2.Diagnostics.Length).IsEqualTo(0);

      var assemblyStep = genResult.TrackedSteps["AssemblyModel"];
      var assemblyReason = assemblyStep[0].Outputs[0].Reason;

      await Assert.That(assemblyReason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged).IsTrue();

      var allOutputReasons = genResult.TrackedOutputSteps
         .SelectMany(static kvp => kvp.Value)
         .SelectMany(static step => step.Outputs)
         .Select(static o => o.Reason)
         .ToList();

      await Assert.That(allOutputReasons.Count).IsGreaterThan(0);
      await Assert.That(allOutputReasons.All(static r => r is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged)).IsTrue();
   }
}
