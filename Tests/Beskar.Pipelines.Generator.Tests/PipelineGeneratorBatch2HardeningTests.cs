using System.Collections.Immutable;
using System.Runtime.Loader;
using Beskar.Pipelines.Generator.Helpers.Code;
using Beskar.Pipelines.Generator.Helpers.Memory;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Beskar.Pipelines.Generator.Tests;

public sealed class PipelineGeneratorBatch2HardeningTests
{
   [Test]
   public async Task BuilderEmitsNativeAotClosedGenericStageAndEventDispatchRegistrations()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Microsoft.Extensions.DependencyInjection;

         namespace Sample;

         [PipelineStage(460, Lifetime = ServiceLifetime.Scoped)]
         public sealed class CustomScopedStage<TReq, TResp> : IPipelineStage<TReq, TResp>
         {
            public ValueTask<TResp> ExecuteAsync<TNext>(TReq request, PipelineContext context, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TReq, TResp>
               => next.InvokeAsync(request, context, ct);
         }

         public readonly record struct StructCmd(int X) : ICommand<PipelineResult<int>>;

         public sealed class StructCmdHandler : ICommandHandler<StructCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(StructCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(r.X));
         }

         [DistributedEvent("orders/created")]
         public sealed record OrderCreated(int Id) : IEvent;

         public sealed class OrderCreatedHandler : IEventHandler<OrderCreated>
         {
            public ValueTask HandleAsync(OrderCreated e, PipelineContext c, CancellationToken ct)
               => ValueTask.CompletedTask;
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var builder = GetGeneratedSource(result, "BeskarPipelines.Builder.g.cs");

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(builder.Contains("TryAddSingleton<global::Beskar.Pipelines.Stages.MetricsStage<global::Sample.StructCmd, global::Beskar.Pipelines.Contracts.Models.PipelineResult<int>>>()", StringComparison.Ordinal)).IsTrue();
      await Assert.That(builder.Contains("TryAddScoped<global::Sample.CustomScopedStage<global::Sample.StructCmd, global::Beskar.Pipelines.Contracts.Models.PipelineResult<int>>>()", StringComparison.Ordinal)).IsTrue();
      await Assert.That(builder.Contains("TryAddSingleton<global::Beskar.Pipelines.Dispatch.PipelineEventDispatch<global::Sample.OrderCreated>>()", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task NestedSendAsyncRestoresOuterRequestNamePoliciesAndSuppressRetry()
   {
      const string source = """
         using System;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Beskar.Pipelines.DependencyInjection;
         using Beskar.Pipelines.Transports;
         using Microsoft.Extensions.DependencyInjection;

         namespace Sample;

         public sealed record InnerSyncQuery(bool ShouldThrow = false) : IQuery<int>;

         public sealed class InnerSyncHandler : IQueryHandler<InnerSyncQuery, int>
         {
            public ValueTask<int> HandleAsync(InnerSyncQuery q, PipelineContext c, CancellationToken ct)
            {
               c.SuppressRetry = true;

               if (q.ShouldThrow)
               {
                  throw new InvalidOperationException("inner-boom");
               }

               return ValueTask.FromResult(c.RequestName == nameof(InnerSyncQuery) ? 10 : -1);
            }
         }

         public sealed record InnerAsyncQuery(TaskCompletionSource Gate) : IQuery<int>;

         public sealed class InnerAsyncHandler : IQueryHandler<InnerAsyncQuery, int>
         {
            public async ValueTask<int> HandleAsync(InnerAsyncQuery q, PipelineContext c, CancellationToken ct)
            {
               c.SuppressRetry = true;
               await q.Gate.Task.ConfigureAwait(false);
               return c.RequestName == nameof(InnerAsyncQuery) ? 20 : -1;
            }
         }

         [RateLimit("outer-rl", 5, 60)]
         [PipelineRetry(3, 0)]
         public sealed record OuterCmd : ICommand<PipelineResult<string>>;

         public sealed class OuterHandler(IPipelineDispatcher dispatcher) : ICommandHandler<OuterCmd, PipelineResult<string>>
         {
            public async ValueTask<PipelineResult<string>> HandleAsync(OuterCmd r, PipelineContext c, CancellationToken ct)
            {
               var syncVal = await dispatcher.SendAsync(new InnerSyncQuery(), c, ct);
               var afterSync = $"{c.RequestName}|{c.RateLimitPolicy?.Bucket}|{c.RetryPolicy?.MaxAttempts}|{c.SuppressRetry}";

               var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
               var asyncTask = dispatcher.SendAsync(new InnerAsyncQuery(gate), c, ct).AsTask();
               gate.TrySetResult();
               var asyncVal = await asyncTask;
               var afterAsync = $"{c.RequestName}|{c.RateLimitPolicy?.Bucket}|{c.RetryPolicy?.MaxAttempts}|{c.SuppressRetry}";

               try
               {
                  await dispatcher.SendAsync(new InnerSyncQuery(ShouldThrow: true), c, ct);
               }
               catch (InvalidOperationException)
               {
               }

               var afterThrow = $"{c.RequestName}|{c.RateLimitPolicy?.Bucket}|{c.RetryPolicy?.MaxAttempts}|{c.SuppressRetry}";
               return PipelineResult<string>.Ok($"{syncVal}+{asyncVal}|{afterSync}|{afterAsync}|{afterThrow}");
            }
         }

         public static class NestedVerifier
         {
            public static async Task<string> RunAsync()
            {
               var services = new ServiceCollection();
               services.AddBeskarPipelines().AddGeneratedPipelineHandlers();

               await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
               {
                  ValidateOnBuild = true,
                  ValidateScopes = true
               });

               await using var scope = provider.CreateAsyncScope();
               var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
               var res = await dispatcher.SendAsync(new OuterCmd(), new InMemoryTransportContext());
               return res.Value;
            }
         }
         """;

      var output = await CompileAndInvokeStringAsync("NestedSendTestAsm", source, "Sample.NestedVerifier", "RunAsync");

      await Assert.That(output).IsEqualTo("10+20|OuterCmd|outer-rl|3|False|OuterCmd|outer-rl|3|False|OuterCmd|outer-rl|3|False");
   }

   [Test]
   public async Task GeneratedInvokeParallelAsyncAwaitsStartedHandlersWhenLaterHandlerThrowsSynchronously()
   {
      const string source = """
         using System;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Beskar.Pipelines.DependencyInjection;
         using Beskar.Pipelines.Transports;
         using Microsoft.Extensions.DependencyInjection;

         namespace Sample;

         public sealed record ParallelEvt(TaskCompletionSource Started, TaskCompletionSource Release) : IEvent;

         public sealed class StateBox
         {
            public bool FirstCompleted { get; set; }
         }

         public sealed class AAsyncEventHandler(StateBox state) : IEventHandler<ParallelEvt>
         {
            public async ValueTask HandleAsync(ParallelEvt e, PipelineContext c, CancellationToken ct)
            {
               e.Started.TrySetResult();
               await e.Release.Task.ConfigureAwait(false);
               state.FirstCompleted = true;
            }
         }

         public sealed class BSyncThrowEventHandler : IEventHandler<ParallelEvt>
         {
            public ValueTask HandleAsync(ParallelEvt e, PipelineContext c, CancellationToken ct)
               => throw new InvalidOperationException("sync-event-fail");
         }

         public static class ParallelEventVerifier
         {
            public static async Task<string> RunAsync()
            {
               var state = new StateBox();
               var services = new ServiceCollection();
               services.AddSingleton(state);
               services.AddBeskarPipelines().AddGeneratedPipelineHandlers();

               await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
               {
                  ValidateOnBuild = true,
                  ValidateScopes = true
               });

               await using var scope = provider.CreateAsyncScope();
               var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
               var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
               var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
               var ctx = dispatcher.RentContext(new InMemoryTransportContext());

               try
               {
                  var task = dispatcher.PublishParallelAsync(new ParallelEvt(started, release), ctx).AsTask();
                  await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                  var pendingWhileHeld = !task.IsCompleted;
                  release.TrySetResult();

                  var caughtSync = false;

                  try
                  {
                     await task;
                  }
                  catch (InvalidOperationException ex) when (ex.Message == "sync-event-fail")
                  {
                     caughtSync = true;
                  }

                  return $"{pendingWhileHeld}|{state.FirstCompleted}|{caughtSync}";
               }
               finally
               {
                  dispatcher.ReturnContext(ctx);
               }
            }
         }
         """;

      var output = await CompileAndInvokeStringAsync("ParallelEvtTestAsm", source, "Sample.ParallelEventVerifier", "RunAsync");

      await Assert.That(output).IsEqualTo("True|True|True");
   }

   [Test]
   public async Task StageOnlyAssemblyWithExportPipelineStageGeneratesBuilderExtensions()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         [assembly: PipelineModule("SharedStages")]
         [assembly: ExportPipelineStage(typeof(Shared.Stages.AuditTraceStage<,>))]

         namespace Shared.Stages;

         [PipelineStage(465)]
         public sealed class AuditTraceStage<TReq, TResp> : IPipelineStage<TReq, TResp>
         {
            public ValueTask<TResp> ExecuteAsync<TNext>(TReq request, PipelineContext context, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TReq, TResp>
               => next.InvokeAsync(request, context, ct);
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var builder = GetGeneratedSource(result, "BeskarPipelines.Builder.g.cs");

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(builder.Contains("AddSharedStagesPipelineHandlers", StringComparison.Ordinal)).IsTrue();
      await Assert.That(builder.Contains("typeof(global::Shared.Stages.AuditTraceStage<,>)", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task ExportPipelineStageRejectsInternalAndInvalidStagesWithBP0002()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         [assembly: ExportPipelineStage(typeof(Sample.InternalStage<,>))]
         [assembly: ExportPipelineStage(typeof(Sample.MissingAttrStage<,>))]
         [assembly: ExportPipelineStage(typeof(string))]

         namespace Sample;

         [PipelineStage(150)]
         internal sealed class InternalStage<TReq, TResp> : IPipelineStage<TReq, TResp>
         {
            public ValueTask<TResp> ExecuteAsync<TNext>(TReq request, PipelineContext context, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TReq, TResp>
               => next.InvokeAsync(request, context, ct);
         }

         public sealed class MissingAttrStage<TReq, TResp> : IPipelineStage<TReq, TResp>
         {
            public ValueTask<TResp> ExecuteAsync<TNext>(TReq request, PipelineContext context, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TReq, TResp>
               => next.InvokeAsync(request, context, ct);
         }
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));
      var bp0002 = result.Diagnostics.Where(static d => d.Id == "BP0002").ToArray();

      await Assert.That(bp0002.Length).IsEqualTo(3);
   }

   [Test]
   public async Task InternalsVisibleToAssembliesCompileWithoutExtensionClassCollisions()
   {
      const string moduleASource = """
         using System.Runtime.CompilerServices;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         [assembly: PipelineModule("ModuleA")]
         [assembly: InternalsVisibleTo("ModuleB")]

         namespace ModuleA;

         [HttpEndpoint("GET", "/a/{id}")]
         internal sealed record InternalCmdA([property: FromRouteParam("id")] int Id) : ICommand<PipelineResult<int>>;

         internal sealed class InternalHandlerA : ICommandHandler<InternalCmdA, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(InternalCmdA r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(r.Id));
         }
         """;

      const string moduleBSource = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines;
         using Beskar.Pipelines.AspNetCore.Http;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Beskar.Pipelines.DependencyInjection;
         using Beskar.Pipelines.Transports;
         using Microsoft.AspNetCore.Routing;
         using Microsoft.Extensions.DependencyInjection;
         using ModuleA;

         [assembly: PipelineModule("ModuleB")]

         namespace ModuleB;

         [HttpEndpoint("GET", "/b/{id}")]
         internal sealed record InternalCmdB([property: FromRouteParam("id")] int Id) : ICommand<PipelineResult<int>>;

         internal sealed class InternalHandlerB : ICommandHandler<InternalCmdB, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(InternalCmdB r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(r.Id * 2));
         }

         public static class IvtVerifier
         {
            public static void WireEndpoints(IEndpointRouteBuilder endpoints)
            {
               endpoints.MapModuleAPipelineEndpoints();
               endpoints.MapModuleBPipelineEndpoints();
            }

            public static async Task<string> RunAsync()
            {
               var services = new ServiceCollection();
               services
                  .AddBeskarPipelines()
                  .AddModuleAPipelineHandlers()
                  .AddModuleBPipelineHandlers();

               await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
               {
                  ValidateOnBuild = true,
                  ValidateScopes = true
               });

               await using var scope = provider.CreateAsyncScope();
               var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
               var a = await dispatcher.SendAsync(new InternalCmdA(5), new InMemoryTransportContext());
               var b = await dispatcher.SendAsync(new InternalCmdB(6), new InMemoryTransportContext());
               return $"{a.Value}|{b.Value}";
            }
         }
         """;

      var modA = EmitAssembly("ModuleA", moduleASource, []);
      var modB = EmitAssembly("ModuleB", moduleBSource, [modA.Reference]);

      var alc = new AssemblyLoadContext("IvtCollisionTest", isCollectible: true);

      try
      {
         using var streamA = new MemoryStream(modA.PeBytes);
         using var streamB = new MemoryStream(modB.PeBytes);
         alc.LoadFromStream(streamA);
         var asmB = alc.LoadFromStream(streamB);

         var verifier = asmB.GetType("ModuleB.IvtVerifier", throwOnError: true)!;
         var result = await (Task<string>)verifier.GetMethod("RunAsync")!.Invoke(null, null)!;

         await Assert.That(result).IsEqualTo("5|12");
      }
      finally
      {
         alc.Unload();
      }
   }

   [Test]
   public async Task EventHandlersHonorPipelineHandlerServiceLifetime()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Microsoft.Extensions.DependencyInjection;

         namespace Sample;

         public sealed record Evt(int Id) : IEvent;

         [PipelineHandler(ServiceLifetime.Singleton)]
         public sealed class SingletonEvtHandler : IEventHandler<Evt>
         {
            public ValueTask HandleAsync(Evt e, PipelineContext c, CancellationToken ct) => ValueTask.CompletedTask;
         }

         [PipelineHandler(ServiceLifetime.Transient)]
         public sealed class TransientEvtHandler : IEventHandler<Evt>
         {
            public ValueTask HandleAsync(Evt e, PipelineContext c, CancellationToken ct) => ValueTask.CompletedTask;
         }

         public sealed class DefaultScopedEvtHandler : IEventHandler<Evt>
         {
            public ValueTask HandleAsync(Evt e, PipelineContext c, CancellationToken ct) => ValueTask.CompletedTask;
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var builder = GetGeneratedSource(result, "BeskarPipelines.Builder.g.cs");

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(builder.Contains("TryAddSingleton<global::Sample.SingletonEvtHandler>()", StringComparison.Ordinal)).IsTrue();
      await Assert.That(builder.Contains("TryAddTransient<global::Sample.TransientEvtHandler>()", StringComparison.Ordinal)).IsTrue();
      await Assert.That(builder.Contains("TryAddScoped<global::Sample.DefaultScopedEvtHandler>()", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task ExplicitInterfaceImplementationsAcrossAllHandlersAndStagesCompileCleanly()
   {
      const string source = """
         using System.Collections.Generic;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [PipelineStage(1)]
         public sealed class ExplicitOuterStage<TReq, TResp> : IPipelineStage<TReq, TResp>
         {
            ValueTask<TResp> IPipelineStage<TReq, TResp>.ExecuteAsync<TNext>(TReq request, PipelineContext context, TNext next, CancellationToken ct)
               => next.InvokeAsync(request, context, ct);
         }

         [RawPipeline]
         public sealed record RawCmd : ICommand<int>;

         public sealed class ExplicitRawHandler : ICommandHandler<RawCmd, int>
         {
            ValueTask<int> ICommandHandler<RawCmd, int>.HandleAsync(RawCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(1);
         }

         public sealed record NormalQ : IQuery<PipelineResult<int>>;

         public sealed class ExplicitQueryHandler : IQueryHandler<NormalQ, PipelineResult<int>>
         {
            ValueTask<PipelineResult<int>> IQueryHandler<NormalQ, PipelineResult<int>>.HandleAsync(NormalQ q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(2));
         }

         public sealed record StreamQ : IStreamQuery<int>;

         public sealed class ExplicitStreamHandler : IStreamQueryHandler<StreamQ, int>
         {
            async IAsyncEnumerable<int> IStreamQueryHandler<StreamQ, int>.HandleAsync(StreamQ q, PipelineContext c, CancellationToken ct)
            {
               yield return 3;
               await Task.CompletedTask;
            }
         }

         public sealed record Evt : IEvent;

         public sealed class ExplicitEvtHandler : IEventHandler<Evt>
         {
            ValueTask IEventHandler<Evt>.HandleAsync(Evt e, PipelineContext c, CancellationToken ct)
               => ValueTask.CompletedTask;
         }
         """;

      var (comp, result) = RunAndCompile(source);

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
   }

   [Test]
   public async Task FileLocalPrivateNestedKeywordsNestedAttributesAndGenericDistributedEventsHandledCleanly()
   {
      const string validSource = """
         using System;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace App.@event;

         public static class OuterA
         {
            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
            public sealed class TagAttribute : Attribute;
         }

         public static class OuterB
         {
            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
            public sealed class TagAttribute : Attribute;
         }

         [PipelineStage(455, RequiresAttribute = typeof(OuterA.TagAttribute))]
         public sealed class OnlyOuterAStage<TReq, TResp> : IPipelineStage<TReq, TResp>
         {
            public ValueTask<TResp> ExecuteAsync<TNext>(TReq request, PipelineContext context, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TReq, TResp>
               => next.InvokeAsync(request, context, ct);
         }

         [OuterB.Tag]
         [HttpEndpoint("GET", "/k/{class}")]
         public sealed record KeywordQuery(
            [property: FromRouteParam("class")] string @class,
            [property: FromQueryParam("default")] int @default = 1)
            : IQuery<PipelineResult<string>>;

         public sealed class KeywordHandler : IQueryHandler<KeywordQuery, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(KeywordQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok(q.@class));
         }

         [DistributedEvent("generic/evt")]
         public sealed record GenericEvt<T>(T Value) : IEvent;
         """;

      var (comp, result) = RunAndCompile(validSource);
      var dispatch = GetGeneratedSource(result, "BeskarPipelines.Dispatch.g.cs");

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(dispatch.Contains("OnlyOuterAStage", StringComparison.Ordinal)).IsFalse();
      await Assert.That(dispatch.Contains("GenericEvt", StringComparison.Ordinal)).IsFalse();

      const string inaccessibleSource = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public sealed record PubCmd : ICommand<int>;

         file sealed class FileHandler : ICommandHandler<PubCmd, int>
         {
            public ValueTask<int> HandleAsync(PubCmd r, PipelineContext c, CancellationToken ct) => ValueTask.FromResult(1);
         }

         public sealed class Container
         {
            private sealed class PrivateHandler : ICommandHandler<PubCmd, int>
            {
               public ValueTask<int> HandleAsync(PubCmd r, PipelineContext c, CancellationToken ct) => ValueTask.FromResult(2);
            }
         }
         """;

      var (_, inaccResult) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(inaccessibleSource));
      var bp0003 = inaccResult.Diagnostics.Where(static d => d.Id == "BP0003").ToArray();

      await Assert.That(bp0003.Length).IsEqualTo(2);
   }

   [Test]
   public async Task StageGenericConstraintsSwappedParamsGenericOuterDerivedFailureFactoryAndStructHandlerDiagnosed()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public interface IRespMarker;

         public sealed class Outer<T>
         {
            [PipelineStage(150)]
            public sealed class NestedGenericStage<TReq, TResp> : IPipelineStage<TReq, TResp>
            {
               public ValueTask<TResp> ExecuteAsync<TNext>(TReq request, PipelineContext context, TNext next, CancellationToken ct)
                  where TNext : struct, IPipelineNext<TReq, TResp>
                  => next.InvokeAsync(request, context, ct);
            }
         }

         [PipelineStage(151)]
         public sealed class SwappedStage<TResp, TReq> : IPipelineStage<TReq, TResp>
         {
            public ValueTask<TResp> ExecuteAsync<TNext>(TReq request, PipelineContext context, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TReq, TResp>
               => next.InvokeAsync(request, context, ct);
         }

         [PipelineStage(152, RequiresAttribute = typeof(RateLimitAttribute))]
         public sealed class ConstrainedStage<TReq, TResp> : IPipelineStage<TReq, TResp>
            where TReq : class, new()
            where TResp : IRespMarker
         {
            public ValueTask<TResp> ExecuteAsync<TNext>(TReq request, PipelineContext context, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TReq, TResp>
               => next.InvokeAsync(request, context, ct);
         }

         [RateLimit("b", 5, 60)]
         public readonly record struct StructReq(int X) : ICommand<PipelineResult<int>>;

         public sealed class StructReqHandler : ICommandHandler<StructReq, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(StructReq r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(r.X));
         }

         public class BaseResp : IPipelineFailureFactory<BaseResp>
         {
            public static BaseResp FromError(in PipelineError error) => new();
         }

         public sealed class DerivedResp : BaseResp;

         [Authorize]
         public sealed record DerivedCmd : ICommand<DerivedResp>;

         public sealed class DerivedHandler : ICommandHandler<DerivedCmd, DerivedResp>
         {
            public ValueTask<DerivedResp> HandleAsync(DerivedCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(new DerivedResp());
         }

         public sealed record StructHandlerCmd : ICommand<int>;

         public readonly struct BadStructHandler : ICommandHandler<StructHandlerCmd, int>
         {
            public ValueTask<int> HandleAsync(StructHandlerCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(1);
         }
         """;

      var (comp, result) = RunAndCompile(source);

      await Assert.That(result.Diagnostics.Count(static d => d.Id == "BP0002")).IsEqualTo(2);
      await Assert.That(result.Diagnostics.Count(static d => d.Id == "BP0003")).IsEqualTo(1);
      await Assert.That(result.Diagnostics.Count(static d => d.Id == "BP0004")).IsEqualTo(2);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
   }

   [Test]
   public async Task HttpEndpointSupportsSpanParsableFloatInheritedPropsRouteTemplatesDefaultsAndDirectPipelineUnit()
   {
      const string source = """
         using System;
         using System.Globalization;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Enums;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public enum SortDir { Asc = 1, Desc = 2 }

         public readonly record struct OrderCode(string Value) : ISpanParsable<OrderCode>
         {
            public static OrderCode Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => new(s.ToString());
            public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out OrderCode result)
            {
               result = new OrderCode(s.ToString());
               return !s.IsEmpty;
            }
            public static OrderCode Parse(string s, IFormatProvider? provider) => Parse(s.AsSpan(), provider);
            public static bool TryParse(string? s, IFormatProvider? provider, out OrderCode result)
               => TryParse(s.AsSpan(), provider, out result);
         }

         public abstract class BaseFilter
         {
            public const int DefaultLimit = 25;
            public int Limit { get; init; } = DefaultLimit;
            public int Offset { get; init; } = -1;
            public SortDir Sort { get; init; } = SortDir.Desc;
         }

         [HttpEndpoint("GET", "/items/{ id : int }/{slug:regex(^[a-z]{{2,5}}$)}/{page=1}/{**catchAll}")]
         public sealed class AdvancedGetQuery : BaseFilter, IQuery<PipelineResult<string>>
         {
            public required int Id { get; init; }
            public required string Slug { get; init; }
            public int Page { get; init; } = 1;
            public string? CatchAll { get; init; }
            public float Ratio { get; init; } = 0.5f;
            public short Level { get; init; } = 3;
            public OrderCode? Code { get; init; }
            public TimeSpan Window { get; init; } = TimeSpan.Zero;
         }

         public sealed class AdvancedGetHandler : IQueryHandler<AdvancedGetQuery, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(AdvancedGetQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok(q.Slug));
         }

         [HttpEndpoint("DELETE", "/bulk/{id}", BodyMode = HttpBodyMode.Json)]
         public sealed record DeleteWithJsonBodyCmd(
            [property: FromRouteParam("id")] OrderCode Id,
            string Reason)
            : ICommand<PipelineUnit>;

         public sealed class DeleteWithJsonBodyHandler : ICommandHandler<DeleteWithJsonBodyCmd, PipelineUnit>
         {
            public ValueTask<PipelineUnit> HandleAsync(DeleteWithJsonBodyCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineUnit.Value);
         }

         [HttpEndpoint("GET", "/internal-ctor/{id}")]
         internal sealed class InternalCtorQuery : IQuery<PipelineResult<int>>
         {
            internal InternalCtorQuery(int id)
            {
               Id = id;
            }

            public int Id { get; }
         }

         internal sealed class InternalCtorHandler : IQueryHandler<InternalCtorQuery, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(InternalCtorQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(q.Id));
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var endpointCode = GetGeneratedSource(result, "BeskarPipelines.AspNetCore.g.cs");

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(endpointCode.Contains("float.IsFinite", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("TryParseSpanParsable<global::Sample.OrderCode>", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("http.Response.StatusCode = 204;", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpointCode.Contains("GetRequiredTypeInfo<global::Beskar.Pipelines.Contracts.Models.PipelineUnit>", StringComparison.Ordinal)).IsFalse();
   }

   [Test]
   public async Task HttpEndpointReportsBP0007ForInvalidBindingsWithoutGeneratorCrash()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Enums;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public sealed class ComplexFilter { public string Name { get; set; } = ""; }

         [HttpEndpoint("GET", "/bad1")]
         public sealed record BadScalarQuery([property: FromQueryParam("f")] ComplexFilter Filter) : IQuery<PipelineResult<int>>;

         public sealed class BadScalarHandler : IQueryHandler<BadScalarQuery, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(BadScalarQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }

         [HttpEndpoint("POST", "/bad2/{id}")]
         public sealed class InitOnlyHybridCmd : ICommand<PipelineResult<int>>
         {
            [FromRouteParam("id")]
            public int Id { get; init; }
            public string Name { get; set; } = "";
         }

         public sealed class InitOnlyHybridHandler : ICommandHandler<InitOnlyHybridCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(InitOnlyHybridCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }

         [HttpEndpoint("POST", "/bad3", BodyMode = HttpBodyMode.Pipe)]
         public sealed record FormPipeConflictCmd([property: FromFormParam("x")] string X) : ICommand<PipelineResult<int>>;

         public sealed class FormPipeConflictHandler : ICommandHandler<FormPipeConflictCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(FormPipeConflictCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }

         [HttpEndpoint("GET", "/bad4", BodyMode = (HttpBodyMode)99)]
         public sealed record OutOfRangeBodyModeQuery : IQuery<PipelineResult<int>>;

         public sealed class OutOfRangeBodyModeHandler : IQueryHandler<OutOfRangeBodyModeQuery, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(OutOfRangeBodyModeQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }

         [HttpEndpoint("GET", "/bad5")]
         public sealed class UnbindableRequiredQuery : IQuery<PipelineResult<int>>
         {
            public required ComplexFilter Filter { get; init; }
         }

         public sealed class UnbindableRequiredHandler : IQueryHandler<UnbindableRequiredQuery, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(UnbindableRequiredQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var bp0007 = result.Diagnostics.Where(static d => d.Id == "BP0007").ToArray();

      await Assert.That(bp0007.Length).IsEqualTo(5);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
   }

   [Test]
   public async Task DualInterfaceSameClassReportsBP0001AndPartialDeclarationsDeduplicateDiagnostics()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public sealed record DualReq : ICommand<int>, IQuery<int>;

         public sealed class DualHandler : ICommandHandler<DualReq, int>, IQueryHandler<DualReq, int>
         {
            public ValueTask<int> HandleAsync(DualReq r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(1);
         }

         [PipelineStage(150)]
         public partial class BadPartialStage;

         public partial class BadPartialStage
         {
            public int Value { get; set; }
         }
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));

      await Assert.That(result.Diagnostics.Count(static d => d.Id == "BP0001")).IsEqualTo(1);
      await Assert.That(result.Diagnostics.Count(static d => d.Id == "BP0002")).IsEqualTo(1);
   }

   [Test]
   public async Task EditingCommentsAndBlankLinesAboveHandlerHitsIncrementalCache()
   {
      const string sourceV1 = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [Authorize]
         public sealed record ShiftCmd(int X) : ICommand<PipelineResult<int>>;

         public sealed class ShiftHandler : ICommandHandler<ShiftCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(ShiftCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(r.X));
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
         public sealed record ShiftCmd(int X) : ICommand<PipelineResult<int>>;




         public sealed class ShiftHandler : ICommandHandler<ShiftCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(ShiftCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(r.X));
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

   [Test]
   public async Task AllowAnonymousAndSkipPipelineStageClearUnusedContextPolicies()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Beskar.Pipelines.Stages;

         namespace Sample;

         [Authorize]
         [AllowAnonymous]
         [RateLimit("b", 5, 60)]
         [SkipPipelineStage(typeof(RateLimitStage<,>))]
         public sealed record ClearedCmd : ICommand<PipelineResult<int>>;

         public sealed class ClearedHandler : ICommandHandler<ClearedCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(ClearedCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var dispatch = GetGeneratedSource(result, "BeskarPipelines.Dispatch.g.cs");

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(dispatch.Contains("__Auth_0", StringComparison.Ordinal)).IsFalse();
      await Assert.That(dispatch.Contains("__Rate_0", StringComparison.Ordinal)).IsFalse();
      await Assert.That(dispatch.Contains("context.AuthorizationRequirement = null;", StringComparison.Ordinal)).IsTrue();
      await Assert.That(dispatch.Contains("context.RateLimitPolicy = null;", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task BufferWriterAndTextWriterIndentSlimGuardEdgeCases()
   {
      var threwAcquireNegative = false;

      try
      {
         Span<char> buf = stackalloc char[16];
         var bw = new BufferWriter<char>(buf);

         try
         {
            bw.AcquireSpan(-1);
         }
         finally
         {
            bw.Dispose();
         }
      }
      catch (ArgumentOutOfRangeException)
      {
         threwAcquireNegative = true;
      }

      var threwNegativeIndent = false;

      try
      {
         Span<char> buf = stackalloc char[16];
         Span<char> indentBuf = stackalloc char[16];
         var tw = new TextWriterIndentSlim(buf, indentBuf, indentSize: -1);
         tw.Dispose();
      }
      catch (ArgumentOutOfRangeException)
      {
         threwNegativeIndent = true;
      }

      Span<char> textBuf = stackalloc char[64];
      Span<char> indBuf = stackalloc char[16];
      var writer = new TextWriterIndentSlim(textBuf, indBuf);
      string rendered;

      try
      {
         writer.UpIndent();
         writer.WriteText(string.Empty);
         writer.WriteLine();
         writer.WriteLine("x");
         rendered = writer.ToString();
      }
      finally
      {
         writer.Dispose();
      }

      await Assert.That(threwAcquireNegative).IsTrue();
      await Assert.That(threwNegativeIndent).IsTrue();
      await Assert.That(rendered).IsEqualTo("\n   x\n");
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

   private static string GetGeneratedSource(GeneratorDriverRunResult result, string fileName)
      => result.GeneratedTrees
         .Single(t => string.Equals(Path.GetFileName(t.FilePath), fileName, StringComparison.Ordinal))
         .GetText()
         .ToString();

   private static (byte[] PeBytes, MetadataReference Reference) EmitAssembly(
      string assemblyName,
      string source,
      ImmutableArray<MetadataReference> extraReferences)
   {
      var baseCompilation = GeneratorTestHarness.CreateCompilation(source).WithAssemblyName(assemblyName);
      var compilation = extraReferences.IsDefaultOrEmpty
         ? baseCompilation
         : baseCompilation.AddReferences(extraReferences);

      var generator = new PipelineGenerator().AsSourceGenerator();
      GeneratorDriver driver = CSharpGeneratorDriver.Create(
         [generator],
         parseOptions: new CSharpParseOptions(LanguageVersion.Preview));

      driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var genDiagnostics);
      var errors = updated.GetDiagnostics()
         .Concat(genDiagnostics)
         .Where(static d => d.Severity == DiagnosticSeverity.Error)
         .ToArray();

      if (errors.Length > 0)
      {
         throw new InvalidOperationException(
            $"Compilation '{assemblyName}' failed:{Environment.NewLine}{string.Join(Environment.NewLine, errors.Select(static e => e.ToString()))}");
      }

      using var peStream = new MemoryStream();
      var emit = updated.Emit(peStream);

      if (!emit.Success)
      {
         throw new InvalidOperationException(
            $"Emit '{assemblyName}' failed:{Environment.NewLine}{string.Join(Environment.NewLine, emit.Diagnostics.Select(static e => e.ToString()))}");
      }

      var bytes = peStream.ToArray();
      return (bytes, MetadataReference.CreateFromImage(bytes));
   }

   private static async Task<string> CompileAndInvokeStringAsync(
      string assemblyName,
      string source,
      string typeName,
      string methodName)
   {
      var emitted = EmitAssembly(assemblyName, source, []);
      var alc = new AssemblyLoadContext(assemblyName + "Alc", isCollectible: true);

      try
      {
         using var stream = new MemoryStream(emitted.PeBytes);
         var asm = alc.LoadFromStream(stream);
         var type = asm.GetType(typeName, throwOnError: true)!;
         return await (Task<string>)type.GetMethod(methodName)!.Invoke(null, null)!;
      }
      finally
      {
         alc.Unload();
      }
   }
}
