using BenchmarkDotNet.Attributes;
using Beskar.Pipelines.AspNetCore.Http;
using Beskar.Pipelines.Benchmarks.Requests;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.Transports;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Benchmarks.Suites;

[MemoryDiagnoser]
[ShortRunJob]
public class PipelineComparisonBenchmarks
{
   private static readonly string[] SupportedLanguages = ["en", "de", "es"];

   private ServiceProvider _provider = null!;
   private IServiceScope _scope = null!;
   private IPipelineDispatcher _dispatcher = null!;
   private InMemoryTransportContext _publicTransport = null!;
   private InMemoryTransportContext _idempotentTransport = null!;
   private DefaultHttpContext _httpContext = null!;
   private Func<BenchPingQuery, Dictionary<string, object?>, Func<Task<int>>, Task<int>>[] _delegateBehaviors = null!;

   [GlobalSetup]
   public void Setup()
   {
      var services = new ServiceCollection();

      services
         .AddBeskarPipelines()
         .UseLocalization(o => o.SupportedLanguages = SupportedLanguages)
         .AddGeneratedPipelineHandlers();

      _provider = services.BuildServiceProvider();
      _scope = _provider.CreateScope();
      _dispatcher = _scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      _publicTransport = new InMemoryTransportContext(correlationId: "corr-cmp-1")
         .WithMetadata("Accept-Language", "de-DE");

      _idempotentTransport = new InMemoryTransportContext(correlationId: "corr-cmp-2")
         .WithMetadata("Idempotency-Key", "bench-replay-1");

      _dispatcher.SendAsync(new BenchIdempotentCommand(77), _idempotentTransport).GetAwaiter().GetResult();
      _dispatcher.SendAsync(new BenchCachedQuery(14), _publicTransport).GetAwaiter().GetResult();

      _httpContext = new DefaultHttpContext();
      _httpContext.Request.Headers["X-Correlation-Id"] = "corr-http-1";
      _httpContext.Request.Headers["Accept-Language"] = "de-DE";

      _delegateBehaviors =
      [
         (_, items, next) =>
         {
            items["corr"] = _publicTransport.CorrelationId;
            return next();
         },
         (_, items, next) =>
         {
            _publicTransport.TryGetMetadata("Accept-Language", out var header);
            items["lang"] = AcceptLanguageParser.Negotiate(header, SupportedLanguages) ?? "en";
            return next();
         }
      ];
   }

   [GlobalCleanup]
   public void Cleanup()
   {
      _scope?.Dispose();
      _provider?.Dispose();
   }

   [Benchmark(Baseline = true)]
   public int ClassicDelegateChainPipeline()
      => ExecuteDelegatePipelineAsync(new BenchPingQuery(41)).GetAwaiter().GetResult();

   [Benchmark]
   public int BeskarCompiledStructPipeline()
      => _dispatcher.SendAsync(new BenchPingQuery(41), _publicTransport).GetAwaiter().GetResult();

   [Benchmark]
   public int BeskarResponseCacheHit()
      => _dispatcher.SendAsync(new BenchCachedQuery(14), _publicTransport).GetAwaiter().GetResult().Value;

   [Benchmark]
   public int BeskarIdempotentReplayHit()
      => _dispatcher.SendAsync(new BenchIdempotentCommand(77), _idempotentTransport).GetAwaiter().GetResult().Value;

   [Benchmark]
   public int BeskarPooledAspNetTransportEndToEnd()
   {
      using var lease = _httpContext.RentPipelineTransport();
      return _dispatcher.SendAsync(new BenchPingQuery(41), lease.Transport).GetAwaiter().GetResult();
   }

   private Task<int> ExecuteDelegatePipelineAsync(BenchPingQuery request)
   {
      var items = new Dictionary<string, object?>(4, StringComparer.Ordinal);
      Func<Task<int>> next = () => Task.FromResult(request.Id + 1);

      for (var i = _delegateBehaviors.Length - 1; i >= 0; i--)
      {
         var behavior = _delegateBehaviors[i];
         var currentNext = next;
         next = () => behavior(request, items, currentNext);
      }

      return next();
   }
}
