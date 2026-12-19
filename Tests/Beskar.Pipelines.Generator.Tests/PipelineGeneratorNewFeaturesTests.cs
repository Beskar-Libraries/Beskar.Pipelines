using System.Collections.Immutable;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Beskar.Pipelines.Generator.Tests;

public sealed class PipelineGeneratorNewFeaturesTests
{
   [Test]
   public async Task ExportPipelineStageAttributeWiresScopedCustomStageAcrossAssemblies()
   {
      const string sharedStagesSource = """
         using System;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Microsoft.Extensions.DependencyInjection;

         [assembly: ExportPipelineStage(typeof(Shared.Stages.SharedScopedTxStage<,>))]

         namespace Shared.Stages;

         public sealed class SharedUnitOfWork
         {
            public Guid ScopeId { get; } = Guid.NewGuid();

            public bool Active { get; set; }
         }

         [PipelineStage(150, Lifetime = ServiceLifetime.Scoped)]
         public sealed class SharedScopedTxStage<TRequest, TResponse>(SharedUnitOfWork uow) : IPipelineStage<TRequest, TResponse>
         {
            public ValueTask<TResponse> ExecuteAsync<TNext>(
               TRequest request,
               PipelineContext context,
               TNext next,
               CancellationToken ct)
               where TNext : struct, IPipelineNext<TRequest, TResponse>
            {
               uow.Active = true;
               return next.InvokeAsync(request, context, ct);
            }
         }
         """;

      const string ordersSource = """
         using System;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Shared.Stages;

         [assembly: PipelineModule("Orders")]

         namespace Orders.Module;

         public sealed record CreateTxOrderCmd(string Sku) : ICommand<PipelineResult<string>>;

         internal sealed class CreateTxOrderHandler(SharedUnitOfWork uow) : ICommandHandler<CreateTxOrderCmd, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(CreateTxOrderCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok($"{r.Sku}:{uow.Active}:{ReferenceEquals(uow, c.RequestServices?.GetService(typeof(SharedUnitOfWork)))}"));
         }
         """;

      const string hostSource = """
         using System.Threading.Tasks;
         using Beskar.Pipelines;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.DependencyInjection;
         using Beskar.Pipelines.Transports;
         using Microsoft.Extensions.DependencyInjection;
         using Orders.Module;
         using Shared.Stages;

         namespace Api.Host;

         public static class CrossAssemblyStageVerifier
         {
            public static async Task<string> RunAsync()
            {
               var services = new ServiceCollection();
               services.AddScoped<SharedUnitOfWork>();
               services
                  .AddBeskarPipelines()
                  .AddOrdersPipelineHandlers();

               await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
               {
                  ValidateOnBuild = true,
                  ValidateScopes = true
               });

               await using var scope = provider.CreateAsyncScope();
               var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
               var res = await dispatcher.SendAsync(new CreateTxOrderCmd("BESKAR"), new InMemoryTransportContext());
               return res.Value;
            }
         }
         """;

      var shared = CompileAssembly("Shared.Stages", sharedStagesSource, runGenerator: true, []);
      var orders = CompileAssembly("Orders.Module", ordersSource, runGenerator: true, [shared.Reference]);
      var host = CompileAssembly("Api.Host", hostSource, runGenerator: false, [shared.Reference, orders.Reference]);

      var alc = new AssemblyLoadContext("ExportedStageTest", isCollectible: true);

      try
      {
         using var s1 = new MemoryStream(shared.PeBytes);
         using var s2 = new MemoryStream(orders.PeBytes);
         using var s3 = new MemoryStream(host.PeBytes);

         alc.LoadFromStream(s1);
         alc.LoadFromStream(s2);
         var hostAsm = alc.LoadFromStream(s3);

         var verifier = hostAsm.GetType("Api.Host.CrossAssemblyStageVerifier", throwOnError: true)!;
         var summary = await (Task<string>)verifier.GetMethod("RunAsync")!.Invoke(null, null)!;

         await Assert.That(summary).IsEqualTo("BESKAR:True:True");
      }
      finally
      {
         alc.Unload();
      }
   }

   [Test]
   [Arguments("ServiceLifetime.Singleton", "TryAddSingleton")]
   [Arguments("ServiceLifetime.Scoped", "TryAddScoped")]
   [Arguments("ServiceLifetime.Transient", "TryAddTransient")]
   public async Task PipelineStageLifetimeEmitsExactDiRegistrationAndExecutionSignature(string lifetimeExpr, string expectedRegistration)
   {
      var source = $$"""
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Microsoft.Extensions.DependencyInjection;

         namespace Sample;

         [PipelineStage(150, Lifetime = {{lifetimeExpr}})]
         public sealed class CustomLifetimeStage<TReq, TRes> : IPipelineStage<TReq, TRes>
         {
            public ValueTask<TRes> ExecuteAsync<TNext>(TReq req, PipelineContext ctx, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TReq, TRes>
               => next.InvokeAsync(req, ctx, ct);
         }

         public sealed record SampleCmd : ICommand<PipelineResult<int>>;

         public sealed class SampleHandler : ICommandHandler<SampleCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(SampleCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var files = GetGeneratedMap(result);
      var builder = files["BeskarPipelines.Builder.g.cs"];

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(builder.Contains($"{expectedRegistration}(typeof(global::Sample.CustomLifetimeStage<,>))", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   [Arguments("int")]
   [Arguments("int?")]
   [Arguments("long")]
   [Arguments("bool")]
   [Arguments("Guid")]
   [Arguments("double")]
   [Arguments("decimal")]
   [Arguments("DateTimeOffset")]
   [Arguments("DateOnly")]
   [Arguments("TimeOnly")]
   [Arguments("string")]
   [Arguments("string?")]
   public async Task FromFormParamCompilesCleanlyAcrossAllScalarAndNullableTypes(string clrType)
   {
      var source = $$"""
         using System;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [HttpEndpoint("POST", "/form")]
         public sealed record FormCmd([property: FromFormParam("f")] {{clrType}} Val) : ICommand<PipelineResult<int>>;

         public sealed class FormHandler : ICommandHandler<FormCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(FormCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var endpoints = GetGeneratedMap(result)["BeskarPipelines.AspNetCore.g.cs"];

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(endpoints.Contains("TryReadFormAsync", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpoints.Contains("TryGetFormString", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpoints.Contains("BindForm", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpoints.Contains("TryReadJsonBodyAsync", StringComparison.Ordinal)).IsFalse();
   }

   [Test]
   public async Task AuthorizedStreamQueryAndFormBodyModeCompileWithAuthGateAndFormBinding()
   {
      const string source = """
         using System.Collections.Generic;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Enums;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [Authorize(Roles = ["admin"])]
         [HttpEndpoint("GET", "/secure-stream/{n}", SseEventName = "evt")]
         public sealed record SecureStreamQ([property: FromRouteParam("n")] int N) : IStreamQuery<int>;

         public sealed class SecureStreamH : IStreamQueryHandler<SecureStreamQ, int>
         {
            public async IAsyncEnumerable<int> HandleAsync(SecureStreamQ q, PipelineContext c, CancellationToken ct)
            {
               yield return q.N;
               await Task.CompletedTask;
            }
         }

         [HttpEndpoint("POST", "/upload-files", BodyMode = HttpBodyMode.Form)]
         public sealed record UploadFilesCmd(string Title) : ICommand<PipelineResult<string>>;

         public sealed class UploadFilesH : ICommandHandler<UploadFilesCmd, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(UploadFilesCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok(r.Title));
         }
         """;

      var (comp, result) = RunAndCompile(source);
      var files = GetGeneratedMap(result);
      var dispatch = files["BeskarPipelines.Dispatch.g.cs"];
      var endpoints = files["BeskarPipelines.AspNetCore.g.cs"];

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(comp.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)).IsFalse();
      await Assert.That(dispatch.Contains("__StreamAuth_0", StringComparison.Ordinal)).IsTrue();
      await Assert.That(dispatch.Contains("EnsureAuthorized", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpoints.Contains("TryAuthorize", StringComparison.Ordinal)).IsTrue();
      await Assert.That(endpoints.Contains("TryReadFormAsync", StringComparison.Ordinal)).IsTrue();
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

   private static (byte[] PeBytes, MetadataReference Reference) CompileAssembly(
      string assemblyName,
      string source,
      bool runGenerator,
      ImmutableArray<MetadataReference> extraReferences)
   {
      var baseCompilation = GeneratorTestHarness.CreateCompilation(source);
      var compilation = baseCompilation
         .WithAssemblyName(assemblyName)
         .AddReferences(extraReferences);

      if (runGenerator)
      {
         var generator = new PipelineGenerator().AsSourceGenerator();
         var driver = CSharpGeneratorDriver.Create(
            [generator],
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview));

         driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var genDiagnostics);

         if (genDiagnostics.Any(static d => d.Severity == DiagnosticSeverity.Error))
         {
            throw new InvalidOperationException(string.Join(Environment.NewLine, genDiagnostics));
         }

         compilation = (CSharpCompilation)updated;
      }

      using var peStream = new MemoryStream();
      var emit = compilation.Emit(peStream);

      if (!emit.Success)
      {
         var errors = emit.Diagnostics
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .Select(static d => d.ToString());

         throw new InvalidOperationException($"Failed compiling {assemblyName}:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
      }

      var bytes = peStream.ToArray();
      return (bytes, MetadataReference.CreateFromImage(bytes));
   }

   private static Dictionary<string, string> GetGeneratedMap(GeneratorDriverRunResult result)
      => result.GeneratedTrees.ToDictionary(
         static t => Path.GetFileName(t.FilePath),
         static t => t.GetText().ToString(),
         StringComparer.Ordinal);
}
