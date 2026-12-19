using System.Collections.Immutable;
using System.Runtime.Loader;
using Beskar.Pipelines.Contracts.Interfaces;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Beskar.Pipelines.Generator.Tests;

public sealed class PipelineGeneratorMultiAssemblyTests
{
   [Test]
   public async Task MultipleAssembliesComposeCleanlyInHostWithCommandsEventsAndEndpoints()
   {
      const string sharedSource = """
         using System.Collections.Concurrent;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;

         namespace Shared.Contracts;

         [DistributedEvent("orders/shared")]
         public sealed record SharedOrderEvent(string OrderId) : IEvent;

         public sealed class SharedLog
         {
            public ConcurrentQueue<string> Entries { get; } = new();
         }

         public sealed class SharedBridge : IExternalEventBridge
         {
            public ConcurrentQueue<string> Topics { get; } = new();

            public System.Threading.Tasks.ValueTask PublishAsync<TEvent>(
               string topic,
               TEvent domainEvent,
               PipelineContext context,
               System.Threading.CancellationToken ct = default)
               where TEvent : IEvent
            {
               Topics.Enqueue(topic);
               return System.Threading.Tasks.ValueTask.CompletedTask;
            }
         }
         """;

      const string ordersSource = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Shared.Contracts;

         [assembly: PipelineModule("Orders")]

         namespace Orders.Module;

         public sealed record CreateOrderCmd(string Sku) : ICommand<PipelineResult<string>>;

         internal sealed class CreateOrderHandler : ICommandHandler<CreateOrderCmd, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(CreateOrderCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok($"order:{r.Sku}"));
         }

         internal sealed record InternalOnlyCmd : ICommand<int>;

         internal sealed class InternalOnlyHandler : ICommandHandler<InternalOnlyCmd, int>
         {
            public ValueTask<int> HandleAsync(InternalOnlyCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(7);
         }

         [HttpEndpoint("GET", "/orders/{code}")]
         public sealed record GetOrderQuery([property: FromRouteParam("code")] string Code)
            : IQuery<PipelineResult<string>>;

         internal sealed class GetOrderHandler : IQueryHandler<GetOrderQuery, PipelineResult<string>>
         {
            public ValueTask<PipelineResult<string>> HandleAsync(GetOrderQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<string>.Ok(q.Code));
         }

         internal sealed class OrdersEventHandler(SharedLog log) : IEventHandler<SharedOrderEvent>
         {
            public ValueTask HandleAsync(SharedOrderEvent e, PipelineContext c, CancellationToken ct)
            {
               log.Entries.Enqueue($"orders:{e.OrderId}");
               return ValueTask.CompletedTask;
            }
         }
         """;

      const string billingSource = """
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines.Contracts.Attributes;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Shared.Contracts;

         namespace Billing.Module;

         public sealed record ChargeInvoiceCmd(decimal Amount) : ICommand<PipelineResult<decimal>>;

         internal sealed class ChargeInvoiceHandler : ICommandHandler<ChargeInvoiceCmd, PipelineResult<decimal>>
         {
            public ValueTask<PipelineResult<decimal>> HandleAsync(ChargeInvoiceCmd r, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<decimal>.Ok(r.Amount * 2m));
         }

         [HttpEndpoint("GET", "/billing/{id}")]
         public sealed record GetInvoiceQuery([property: FromRouteParam("id")] int Id)
            : IQuery<PipelineResult<int>>;

         internal sealed class GetInvoiceHandler : IQueryHandler<GetInvoiceQuery, PipelineResult<int>>
         {
            public ValueTask<PipelineResult<int>> HandleAsync(GetInvoiceQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult(PipelineResult<int>.Ok(q.Id));
         }

         internal sealed class BillingEventHandler(SharedLog log) : IEventHandler<SharedOrderEvent>
         {
            public ValueTask HandleAsync(SharedOrderEvent e, PipelineContext c, CancellationToken ct)
            {
               log.Entries.Enqueue($"billing:{e.OrderId}");
               return ValueTask.CompletedTask;
            }
         }
         """;

      const string hostSource = """
         using System;
         using System.Linq;
         using System.Threading;
         using System.Threading.Tasks;
         using Beskar.Pipelines;
         using Beskar.Pipelines.AspNetCore.Http;
         using Beskar.Pipelines.Contracts.Interfaces;
         using Beskar.Pipelines.Contracts.Models;
         using Beskar.Pipelines.DependencyInjection;
         using Beskar.Pipelines.Transports;
         using Billing.Module;
         using Microsoft.AspNetCore.Routing;
         using Microsoft.Extensions.DependencyInjection;
         using Orders.Module;
         using Shared.Contracts;

         namespace Api.Host;

         public sealed record HostPingQuery : IQuery<string>;

         public sealed class HostPingHandler : IQueryHandler<HostPingQuery, string>
         {
            public ValueTask<string> HandleAsync(HostPingQuery q, PipelineContext c, CancellationToken ct)
               => ValueTask.FromResult("host-ok");
         }

         public static class MultiAssemblyVerifier
         {
            public static void VerifyEndpointSignatureCompiles(IEndpointRouteBuilder endpoints)
            {
               endpoints.MapOrdersPipelineEndpoints();
               endpoints.MapBillingModulePipelineEndpoints();
            }

            public static async Task<string> RunAsync()
            {
               var log = new SharedLog();
               var bridge = new SharedBridge();
               var services = new ServiceCollection();

               services.AddSingleton(log);
               services
                  .AddBeskarPipelines()
                  .UseExternalEventBridge(bridge)
                  .AddOrdersPipelineHandlers()
                  .AddOrdersPipelineHandlers()
                  .AddBillingModulePipelineHandlers()
                  .AddGeneratedPipelineHandlers();

               await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
               {
                  ValidateOnBuild = true,
                  ValidateScopes = true
               });

               await using var scope = provider.CreateAsyncScope();
               var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

               var order = await dispatcher.SendAsync(new CreateOrderCmd("BESKAR"), new InMemoryTransportContext());
               var invoice = await dispatcher.SendAsync(new ChargeInvoiceCmd(25m), new InMemoryTransportContext());
               var ping = await dispatcher.SendAsync(new HostPingQuery(), new InMemoryTransportContext());

               var ctx = dispatcher.RentContext(new InMemoryTransportContext(correlationId: "corr-multi"));

               try
               {
                  await dispatcher.PublishAsync(new SharedOrderEvent("O1"), ctx);
                  await dispatcher.PublishParallelAsync(new SharedOrderEvent("O2"), ctx);
               }
               finally
               {
                  dispatcher.ReturnContext(ctx);
               }

               var entries = string.Join(",", log.Entries.OrderBy(static s => s, StringComparer.Ordinal));
               return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{order.Value}|{invoice.Value}|{ping}|{entries}|bridges={bridge.Topics.Count}");
            }
         }
         """;

      var shared = CompileAssembly("Shared.Contracts", sharedSource, runGenerator: false, []);
      var orders = CompileAssembly("Orders.Module", ordersSource, runGenerator: true, [shared.Reference]);
      var billing = CompileAssembly("Billing.Module", billingSource, runGenerator: true, [shared.Reference]);
      var host = CompileAssembly("Api.Host", hostSource, runGenerator: true, [shared.Reference, orders.Reference, billing.Reference]);

      var alc = new AssemblyLoadContext("MultiAssemblyTest", isCollectible: true);

      try
      {
         using var sharedStream = new MemoryStream(shared.PeBytes);
         using var ordersStream = new MemoryStream(orders.PeBytes);
         using var billingStream = new MemoryStream(billing.PeBytes);
         using var hostStream = new MemoryStream(host.PeBytes);

         alc.LoadFromStream(sharedStream);
         alc.LoadFromStream(ordersStream);
         alc.LoadFromStream(billingStream);
         var hostAsm = alc.LoadFromStream(hostStream);

         var verifierType = hostAsm.GetType("Api.Host.MultiAssemblyVerifier", throwOnError: true)!;
         var runMethod = verifierType.GetMethod("RunAsync")!;
         var summary = await (Task<string>)runMethod.Invoke(null, null)!;

         await Assert.That(summary).IsEqualTo("order:BESKAR|50|host-ok|billing:O1,billing:O2,orders:O1,orders:O2|bridges=2");
      }
      finally
      {
         alc.Unload();
      }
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
}
