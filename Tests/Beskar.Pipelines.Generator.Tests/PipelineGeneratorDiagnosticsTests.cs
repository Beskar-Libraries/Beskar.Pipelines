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
}
