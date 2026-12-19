namespace Beskar.Pipelines.Generator.Tests;

public sealed class PipelineGeneratorDiagnosticsTests
{
   [Test]
   public async Task DuplicateCommandHandlersEmitBP0001()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public sealed record DupCmd : ICommand<PipelineResult<int>>;

         public sealed class HandlerA : ICommandHandler<DupCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(DupCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(1));
         }

         public sealed class HandlerB : ICommandHandler<DupCmd, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(DupCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(2));
         }
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));

      await Assert.That(result.Diagnostics.Any(static d => d.Id == "BP0001")).IsTrue();
   }

   [Test]
   public async Task DuplicateStreamHandlersEmitBP0001()
   {
      const string source = """
         using System.Collections.Generic;
         using System.Threading;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public sealed record DupStream : IStreamQuery<int>;

         public sealed class StreamA : IStreamQueryHandler<DupStream, int>
         {
            public async IAsyncEnumerable<int> HandleAsync(DupStream q, PipelineContext c, CancellationToken ct) { yield break; }
         }

         public sealed class StreamB : IStreamQueryHandler<DupStream, int>
         {
            public async IAsyncEnumerable<int> HandleAsync(DupStream q, PipelineContext c, CancellationToken ct) { yield break; }
         }
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));

      await Assert.That(result.Diagnostics.Any(static d => d.Id == "BP0001")).IsTrue();
   }

   [Test]
   public async Task InvalidPipelineStageDeclarationsEmitBP0002()
   {
      const string source = """
         using Beskar.Pipelines.Contracts.Attributes;

         namespace Sample;

         [PipelineStage(50)]
         public sealed class BadStageMissingInterface;

         [PipelineStage(60)]
         public abstract class AbstractStage<TReq, TRes>;
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));
      var bp0002Count = result.Diagnostics.Count(static d => d.Id == "BP0002");

      await Assert.That(bp0002Count).IsEqualTo(2);
   }

   [Test]
   public async Task AbstractAndGenericHandlersEmitBP0003()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         public sealed record MyCmd : ICommand<int>;

         public abstract class AbstractHandler : ICommandHandler<MyCmd, int>
         {
            public abstract ValueTask<int> HandleAsync(MyCmd r, PipelineContext c, CancellationToken ct);
         }

         public sealed class GenericHandler<T> : ICommandHandler<MyCmd, int>
         {
            public ValueTask<int> HandleAsync(MyCmd r, PipelineContext c, CancellationToken ct) => ValueTask.FromResult(1);
         }
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));
      var bp0003Count = result.Diagnostics.Count(static d => d.Id == "BP0003");

      await Assert.That(bp0003Count).IsEqualTo(2);
   }

   [Test]
   public async Task MissingResponseContractForAuthorizedOrFeatureGatedRequestEmitsBP0004()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Beskar.Pipelines.FeatureFlags.Attributes;

         namespace Sample;

         [Authorize]
         [FeatureGate("beta")]
         public sealed record RawIntCmd : ICommand<int>;

         public sealed class RawIntHandler : ICommandHandler<RawIntCmd, int>
         {
            public ValueTask<int> HandleAsync(RawIntCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(42);
         }
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));
      var bp0004Count = result.Diagnostics.Count(static d => d.Id == "BP0004");

      await Assert.That(bp0004Count).IsGreaterThanOrEqualTo(2);
   }

   [Test]
   public async Task NonRecordStatefulCachedQueryWithoutCacheKeyEmitsBP0005()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Sample;

         [CacheResponse(60)]
         public sealed class UnsafeCachedClassQuery : IQuery<PipelineResult<string>>
         {
            public int OrderId { get; init; }
         }

         public sealed class UnsafeCachedClassHandler : IQueryHandler<UnsafeCachedClassQuery, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(UnsafeCachedClassQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok("ok"));
         }

         [CacheResponse(60)]
         public sealed class SafeKeyableCachedQuery : IQuery<PipelineResult<string>>, ICacheKeyable
         {
            public int OrderId { get; init; }
            public string GetCacheKey() => OrderId.ToString(System.Globalization.CultureInfo.InvariantCulture);
         }

         public sealed class SafeKeyableCachedHandler : IQueryHandler<SafeKeyableCachedQuery, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(SafeKeyableCachedQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok("ok"));
         }

         [CacheResponse(60)]
         public sealed class SafeStatelessCachedQuery : IQuery<PipelineResult<string>>;

         public sealed class SafeStatelessCachedHandler : IQueryHandler<SafeStatelessCachedQuery, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(SafeStatelessCachedQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok("ok"));
         }
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));
      var bp0005Count = result.Diagnostics.Count(static d => d.Id == "BP0005");

      await Assert.That(bp0005Count).IsEqualTo(1);
   }

   [Test]
   public async Task SameNamedCachedAndIdempotentRequestsAcrossNamespacesUseDistinctScopePrefixes()
   {
      const string source = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Orders
         {
            [CacheResponse(60)]
            public sealed record GetItemQuery(int Id) : IQuery<PipelineResult<string>>;

            public sealed class GetItemHandler : IQueryHandler<GetItemQuery, PipelineResult<string>>
            {
               public ValueTask<PipelineResult<string>> HandleAsync(GetItemQuery q, PipelineContext c, CancellationToken ct)
                  => ValueTask.FromResult(PipelineResult<string>.Ok("orders"));
            }

            [Idempotent(60)]
            public sealed record CreateCommand(int Id) : ICommand<PipelineResult<string>>;

            public sealed class CreateHandler : ICommandHandler<CreateCommand, PipelineResult<string>>
            {
               public ValueTask<PipelineResult<string>> HandleAsync(CreateCommand r, PipelineContext c, CancellationToken ct)
                  => ValueTask.FromResult(PipelineResult<string>.Ok("orders"));
            }
         }

         namespace Billing
         {
            [CacheResponse(60)]
            public sealed record GetItemQuery(int Id) : IQuery<PipelineResult<string>>;

            public sealed class GetItemHandler : IQueryHandler<GetItemQuery, PipelineResult<string>>
            {
               public ValueTask<PipelineResult<string>> HandleAsync(GetItemQuery q, PipelineContext c, CancellationToken ct)
                  => ValueTask.FromResult(PipelineResult<string>.Ok("billing"));
            }

            [Idempotent(60)]
            public sealed record CreateCommand(int Id) : ICommand<PipelineResult<string>>;

            public sealed class CreateHandler : ICommandHandler<CreateCommand, PipelineResult<string>>
            {
               public ValueTask<PipelineResult<string>> HandleAsync(CreateCommand r, PipelineContext c, CancellationToken ct)
                  => ValueTask.FromResult(PipelineResult<string>.Ok("billing"));
            }
         }
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));
      var dispatchCode = result.GeneratedTrees
         .First(static t => Path.GetFileName(t.FilePath) == "BeskarPipelines.Dispatch.g.cs")
         .GetText()
         .ToString();

      await Assert.That(result.Diagnostics.Length).IsEqualTo(0);
      await Assert.That(dispatchCode.Contains("new(\"global::Orders.GetItemQuery\"", StringComparison.Ordinal)).IsTrue();
      await Assert.That(dispatchCode.Contains("new(\"global::Billing.GetItemQuery\"", StringComparison.Ordinal)).IsTrue();
      await Assert.That(dispatchCode.Contains("new(\"global::Orders.CreateCommand\"", StringComparison.Ordinal)).IsTrue();
      await Assert.That(dispatchCode.Contains("new(\"global::Billing.CreateCommand\"", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task UnsupportedSecurityAndPolicyControlsOnStreamQueryEmitBP0006()
   {
      const string source = """
         using System;
         using System.Collections.Generic;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Audit.Attributes;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Beskar.Pipelines.FeatureFlags.Attributes;

         namespace Sample;

         [AttributeUsage(AttributeTargets.Class)]
         public sealed class CustomGuardAttribute : Attribute;

         [PipelineStage(360, RequiresAttribute = typeof(CustomGuardAttribute))]
         public sealed class CustomGuardStage<TReq, TRes> : IPipelineStage<TReq, TRes>
         {
            public ValueTask<TRes> ExecuteAsync<TNext>(TReq request, PipelineContext context, TNext next, CancellationToken ct)
               where TNext : struct, IPipelineNext<TReq, TRes>
               => next.InvokeAsync(request, context, ct);
         }

         [Authorize]
         [RateLimit("stream", 10, 60)]
         [ConcurrencyLimit("stream-c", 2)]
         [PipelineTimeout(5000)]
         [PipelineRetry(2)]
         [CacheResponse(60)]
         [Idempotent(60)]
         [FeatureGate("beta")]
         [Audited("stream.audit")]
         [CustomGuard]
         public sealed record OverDecoratedStream : IStreamQuery<int>, IValidatable
         {
            public bool TryValidate(out PipelineError error)
            {
               error = default;
               return true;
            }
         }

         public sealed class OverDecoratedStreamHandler : IStreamQueryHandler<OverDecoratedStream, int>
         {
            public async IAsyncEnumerable<int> HandleAsync(OverDecoratedStream q, PipelineContext c, CancellationToken ct)
            {
               yield return 1;
               await Task.CompletedTask;
            }
         }

         [Authorize]
         [HttpEndpoint("GET", "/streams/valid")]
         public sealed record ValidAuthorizedStream : IStreamQuery<int>;

         public sealed class ValidAuthorizedStreamHandler : IStreamQueryHandler<ValidAuthorizedStream, int>
         {
            public async IAsyncEnumerable<int> HandleAsync(ValidAuthorizedStream q, PipelineContext c, CancellationToken ct)
            {
               yield return 1;
               await Task.CompletedTask;
            }
         }
         """;

      var (_, result) = GeneratorTestHarness.Run(GeneratorTestHarness.CreateCompilation(source));
      var bp0006 = result.Diagnostics.Where(static d => d.Id == "BP0006").ToList();

      await Assert.That(bp0006.Count).IsEqualTo(10);
      await Assert.That(bp0006.Any(static d => d.GetMessage().Contains("[RateLimit]", StringComparison.Ordinal))).IsTrue();
      await Assert.That(bp0006.Any(static d => d.GetMessage().Contains("[ConcurrencyLimit]", StringComparison.Ordinal))).IsTrue();
      await Assert.That(bp0006.Any(static d => d.GetMessage().Contains("[PipelineTimeout]", StringComparison.Ordinal))).IsTrue();
      await Assert.That(bp0006.Any(static d => d.GetMessage().Contains("[PipelineRetry]", StringComparison.Ordinal))).IsTrue();
      await Assert.That(bp0006.Any(static d => d.GetMessage().Contains("[CacheResponse]", StringComparison.Ordinal))).IsTrue();
      await Assert.That(bp0006.Any(static d => d.GetMessage().Contains("[Idempotent]", StringComparison.Ordinal))).IsTrue();
      await Assert.That(bp0006.Any(static d => d.GetMessage().Contains("[FeatureGate]", StringComparison.Ordinal))).IsTrue();
      await Assert.That(bp0006.Any(static d => d.GetMessage().Contains("[Audited]", StringComparison.Ordinal))).IsTrue();
      await Assert.That(bp0006.Any(static d => d.GetMessage().Contains("[CustomGuard]", StringComparison.Ordinal))).IsTrue();
      await Assert.That(bp0006.Any(static d => d.GetMessage().Contains("IValidatable", StringComparison.Ordinal))).IsTrue();
      await Assert.That(bp0006.Any(static d => d.GetMessage().Contains("ValidAuthorizedStream", StringComparison.Ordinal))).IsFalse();
   }
}
