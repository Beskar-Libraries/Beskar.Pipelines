using BenchmarkDotNet.Attributes;
using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Benchmarks.Requests;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.RateLimiting;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Benchmarks.Suites;

[MemoryDiagnoser]
[ShortRunJob]
public class PipelineHotPathBenchmarks
{
   private static readonly string[] SupportedLangs = ["en", "de", "es"];

   private ServiceProvider _provider = null!;
   private IServiceScope _scope = null!;
   private IPipelineDispatcher _dispatcher = null!;
   private ITokenAuthenticator _authenticator = null!;
   private HmacSessionAuthenticator _coldAuthenticator = null!;
   private FixedWindowRateLimiter _rateLimiter = null!;
   private InMemoryTransportContext _publicTransport = null!;
   private InMemoryTransportContext _protectedTransport = null!;
   private PipelineContext _eventContext = null!;
   private string _validToken = string.Empty;

   [GlobalSetup]
   public void Setup()
   {
      var services = new ServiceCollection();

      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "benchmark-hmac-secret-key-32-bytes!")
         .UseLocalization(o => o.SupportedLanguages = SupportedLangs)
         .AddGeneratedPipelineHandlers();

      _provider = services.BuildServiceProvider();
      _scope = _provider.CreateScope();
      _dispatcher = _scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      _authenticator = _provider.GetRequiredService<ITokenAuthenticator>();

      _coldAuthenticator = new HmacSessionAuthenticator(
         new HmacAuthOptions
         {
            SecretKey = "benchmark-hmac-secret-key-32-bytes!",
            EnableVerifiedTokenCache = false
         });

      _rateLimiter = new FixedWindowRateLimiter();

      _validToken = _authenticator.IssueToken(new PipelinePrincipal(
         "usr_bench",
         "Bench Admin",
         "tenant_1",
         ["admin"],
         ["write"],
         DateTimeOffset.UtcNow.AddHours(24)));

      _publicTransport = new InMemoryTransportContext(correlationId: "corr-bench-1")
         .WithMetadata("Accept-Language", "fr-CH;q=0.4, de-DE;q=0.9, en;q=0.8");

      _protectedTransport = new InMemoryTransportContext(correlationId: "corr-bench-2")
         .WithMetadata("Authorization", $"Bearer {_validToken}")
         .WithMetadata("Accept-Language", "de-DE");

      _eventContext = _dispatcher.RentContext(_publicTransport);
   }

   [GlobalCleanup]
   public void Cleanup()
   {
      if (_dispatcher is not null && _eventContext is not null)
      {
         _dispatcher.ReturnContext(_eventContext);
      }

      _coldAuthenticator?.Dispose();
      _scope?.Dispose();
      _provider?.Dispose();
   }

   [Benchmark]
   public int RawPipelineSingletonQuery()
      => _dispatcher.SendAsync(new BenchRawPingQuery(41), _publicTransport).GetAwaiter().GetResult();

   [Benchmark]
   public int PublicSingletonQueryPipeline()
      => _dispatcher.SendAsync(new BenchPingQuery(41), _publicTransport).GetAwaiter().GetResult();

   [Benchmark]
   public int ProtectedFullPipelineAuthValidationRateLimit()
      => _dispatcher.SendAsync(new BenchProtectedCommand(99), _protectedTransport).GetAwaiter().GetResult().Value;

   [Benchmark]
   public void PublishEventTwoHandlers()
      => _dispatcher.PublishAsync(new BenchEvent(1), _eventContext).GetAwaiter().GetResult();

   [Benchmark]
   public string? AcceptLanguageNegotiate()
      => AcceptLanguageParser.Negotiate("fr-CH;q=0.4, de-DE;q=0.9, en;q=0.8", SupportedLangs);

   [Benchmark]
   public bool RateLimiterTryAcquire()
      => _rateLimiter.TryAcquire("bench", "u1", int.MaxValue, 3600, out _, out _);

   [Benchmark]
   public bool HmacAuthenticateTokenCached()
      => _authenticator.TryAuthenticate(_validToken, out _);

   [Benchmark]
   public bool HmacAuthenticateTokenColdCrypto()
      => _coldAuthenticator.TryAuthenticate(_validToken, out _);
}
