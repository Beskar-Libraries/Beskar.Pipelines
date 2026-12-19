using System.Globalization;
using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Caching;
using Beskar.Pipelines.Concurrency;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Idempotency;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.RateLimiting;
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class CoreStoresTransportsAndBuilderTests
{
   [Test]
   [Arguments("")]
   [Arguments(" ")]
   [Arguments(".")]
   [Arguments("..")]
   [Arguments("abc")]
   [Arguments("a.b.c")]
   [Arguments(".abc")]
   [Arguments("abc.")]
   [Arguments("!!!.!!!")]
   [Arguments("YWJj.AAAA")]
   [Arguments("YWJj.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
   [Arguments("a.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
   public async Task HmacAuthenticatorRejectsMalformedTokenInput(string malformed)
   {
      var clock = new ManualTimeProvider();
      using var auth = new HmacSessionAuthenticator(new HmacAuthOptions { SecretKey = "matrix-fuzz-secret-key-32-bytes!" }, clock);

      await Assert.That(auth.TryAuthenticate(malformed, out var principal)).IsFalse();
      await Assert.That(principal).IsNull();
   }

   [Test]
   [Arguments("simple")]
   [Arguments("a|b")]
   [Arguments("a,b")]
   [Arguments("a%b")]
   [Arguments("%25")]
   [Arguments("%7C")]
   [Arguments("%2C")]
   [Arguments("%25%7C%2C")]
   [Arguments("%%25%%7C%%2C")]
   [Arguments("a|b,c%d|e%257C")]
   [Arguments("unicode-日本語-🚀")]
   public async Task HmacAuthenticatorRoundTripsTrickyEscapedValues(string tricky)
   {
      var clock = new ManualTimeProvider();
      using var auth = new HmacSessionAuthenticator(new HmacAuthOptions { SecretKey = "matrix-escape-secret-key-32byte!" }, clock);

      var token = auth.IssueToken(new PipelinePrincipal(tricky, tricky, tricky, [tricky], [tricky], clock.GetUtcNow().AddHours(1), tricky));
      var ok = auth.TryAuthenticate(token, out var resolved);

      await Assert.That(ok).IsTrue();
      await Assert.That(resolved!.UserId).IsEqualTo(tricky);
      await Assert.That(resolved.DisplayName).IsEqualTo(tricky);
      await Assert.That(resolved.TenantId).IsEqualTo(tricky);
      await Assert.That(resolved.TokenId).IsEqualTo(tricky);
      await Assert.That(resolved.HasRole(tricky)).IsTrue();
      await Assert.That(resolved.HasAllScopes([tricky])).IsTrue();
   }

   [Test]
   public async Task RejectAllTokenAuthenticatorAlwaysFailsAndThrowsOnIssue()
   {
      var auth = new RejectAllTokenAuthenticator();

      await Assert.That(auth.TryAuthenticate("anything.atall", out var principal)).IsFalse();
      await Assert.That(principal).IsNull();
      await Assert.That(() => auth.IssueToken(PipelinePrincipal.Anonymous)).Throws<InvalidOperationException>();
   }

   [Test]
   [Arguments(64, 80, false)]
   [Arguments(64, 80, true)]
   [Arguments(64, 150, false)]
   public async Task InMemoryResponseCachePrunesExpiredAndEvictsLiveWhenBounded(
      int maxEntries,
      int insertCount,
      bool advanceBeforeOverflow)
   {
      var clock = new ManualTimeProvider();
      var cache = new InMemoryResponseCache(clock, maxEntries);

      for (var i = 0; i < maxEntries; i++)
      {
         cache.Set(string.Create(CultureInfo.InvariantCulture, $"k-{i}"), i, TimeSpan.FromSeconds(10));
      }

      if (advanceBeforeOverflow)
      {
         clock.Advance(TimeSpan.FromSeconds(15));
      }

      for (var i = maxEntries; i < insertCount; i++)
      {
         cache.Set(string.Create(CultureInfo.InvariantCulture, $"k-{i}"), i, TimeSpan.FromSeconds(60));
      }

      await Assert.That(cache.Count).IsLessThanOrEqualTo(maxEntries + 8);
      await Assert.That(cache.TryGet<int>(string.Create(CultureInfo.InvariantCulture, $"k-{insertCount - 1}"), out var last) && last == insertCount - 1).IsTrue();

      if (advanceBeforeOverflow)
      {
         await Assert.That(cache.TryGet<int>("k-0", out _)).IsFalse();
      }
   }

   [Test]
   public async Task InMemoryResponseCacheHandlesExpirationAndBlankKeys()
   {
      var clock = new ManualTimeProvider();
      var cache = new InMemoryResponseCache(clock, 64);

      await Assert.That(() => cache.Set("   ", 1, TimeSpan.FromSeconds(5))).Throws<ArgumentException>();

      cache.Set("ttl-key", "hello", TimeSpan.FromSeconds(5));
      await Assert.That(cache.TryGet<string>("ttl-key", out var v) && v == "hello").IsTrue();

      clock.Advance(TimeSpan.FromSeconds(5));
      await Assert.That(cache.TryGet<string>("ttl-key", out _)).IsFalse();
      await Assert.That(cache.Count).IsEqualTo(0);
   }

   [Test]
   [Arguments(0, 0)]
   [Arguments(-5, -10)]
   [Arguments(1, 1)]
   [Arguments(3, 10)]
   public async Task FixedWindowRateLimiterClampsNonPositivePermitsAndWindowSeconds(int permits, int windowSeconds)
   {
      var clock = new ManualTimeProvider();
      var limiter = new FixedWindowRateLimiter(clock, 64);
      var effectivePermits = Math.Max(1, permits);

      for (var i = 0; i < effectivePermits; i++)
      {
         var ok = limiter.TryAcquire("b", "p", permits, windowSeconds, out _, out _);
         await Assert.That(ok).IsTrue();
      }

      var limited = limiter.TryAcquire("b", "p", permits, windowSeconds, out var rem, out var retryAfter);

      await Assert.That(limited).IsFalse();
      await Assert.That(rem).IsEqualTo(0);
      await Assert.That(retryAfter).IsGreaterThanOrEqualTo(1);
   }

   [Test]
   [Arguments(0)]
   [Arguments(-3)]
   [Arguments(1)]
   [Arguments(4)]
   public async Task ConcurrencyLimiterClampsNonPositiveMaxConcurrent(int maxConcurrent)
   {
      var limiter = new InMemoryConcurrencyLimiter();
      var effective = Math.Max(1, maxConcurrent);

      for (var i = 0; i < effective; i++)
      {
         await Assert.That(limiter.TryEnter("b", maxConcurrent)).IsTrue();
      }

      await Assert.That(limiter.TryEnter("b", maxConcurrent)).IsFalse();

      for (var i = 0; i < effective; i++)
      {
         limiter.Exit("b");
      }

      await Assert.That(limiter.TryEnter("b", maxConcurrent)).IsTrue();
   }

   [Test]
   public async Task RawHttpAndWebSocketTransportsThrowWhenUnattachedPipesAccessed()
   {
      var raw = new RawHttpTransportContext();
      var ws = new WebSocketTransportContext();

      await Assert.That(() => raw.InputPipe).Throws<InvalidOperationException>();
      await Assert.That(() => raw.OutputPipe).Throws<InvalidOperationException>();
      await Assert.That(() => ws.InputPipe).Throws<InvalidOperationException>();
      await Assert.That(() => ws.OutputPipe).Throws<InvalidOperationException>();

      raw.SetContentType("application/json");
      raw.SetCookie("s", "1", CookieSpec.SecureSession(TimeSpan.FromMinutes(5)));
      raw.DeleteCookie("s");
      raw.SetResponseMetadata("X-R", "ok");

      ws.SetContentType("application/octet-stream");
      ws.SetResponseMetadata("X-W", "ok");

      await Assert.That(raw.ResponseContentType).IsEqualTo("application/json");
      await Assert.That(raw.ResponseHeaders["X-R"]).IsEqualTo("ok");
      await Assert.That(raw.SetCookieHeaders.Count).IsEqualTo(2);
      await Assert.That(ws.ResponseContentType).IsEqualTo("application/octet-stream");
      await Assert.That(ws.ResponseHeaders["X-W"]).IsEqualTo("ok");
   }

   [Test]
   public async Task PipelineBuilderExtensionsAllInstanceAndGenericOverloadsResolveCleanly()
   {
      var clock = new ManualTimeProvider();
      var instanceServices = new ServiceCollection();

      instanceServices
         .AddBeskarPipelines()
         .UseTimeProvider(clock)
         .UseRateLimiter(new FixedWindowRateLimiter(clock))
         .UseTokenRevocationStore(new InMemoryTokenRevocationStore(clock))
         .UseIdempotencyStore(new InMemoryIdempotencyStore(clock))
         .UseConcurrencyLimiter(new InMemoryConcurrencyLimiter())
         .UseResponseCache(new InMemoryResponseCache(clock))
         .UseExceptionObserver(new RecordingExceptionObserver())
         .UseExternalEventBridge(new RecordingExternalEventBridge())
         .UseLocalization(o => o.SupportedLanguages = ["en", "de"])
         .UseHmacAuthentication(o => o.SecretKey = "builder-ext-instance-key-32byte!")
         .AddGeneratedPipelineHandlers();

      await using var instanceProvider = instanceServices.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await Assert.That(instanceProvider.GetRequiredService<TimeProvider>()).IsSameReferenceAs(clock);
      await Assert.That(instanceProvider.GetRequiredService<IRateLimiter>()).IsTypeOf<FixedWindowRateLimiter>();
      await Assert.That(instanceProvider.GetRequiredService<ITokenRevocationStore>()).IsTypeOf<InMemoryTokenRevocationStore>();
      await Assert.That(instanceProvider.GetRequiredService<IIdempotencyStore>()).IsTypeOf<InMemoryIdempotencyStore>();
      await Assert.That(instanceProvider.GetRequiredService<IConcurrencyLimiter>()).IsTypeOf<InMemoryConcurrencyLimiter>();
      await Assert.That(instanceProvider.GetRequiredService<IResponseCache>()).IsTypeOf<InMemoryResponseCache>();
      await Assert.That(instanceProvider.GetRequiredService<IPipelineExceptionObserver>()).IsTypeOf<RecordingExceptionObserver>();
      await Assert.That(instanceProvider.GetRequiredService<IExternalEventBridge>()).IsTypeOf<RecordingExternalEventBridge>();

      var genericServices = new ServiceCollection();

      genericServices
         .AddBeskarPipelines()
         .UseAuthenticator<RejectAllTokenAuthenticator>()
         .UseLocalizer<DictionaryPipelineLocalizer>()
         .UseRateLimiter<FixedWindowRateLimiter>()
         .UseTokenRevocationStore<InMemoryTokenRevocationStore>()
         .UseIdempotencyStore<InMemoryIdempotencyStore>()
         .UseConcurrencyLimiter<InMemoryConcurrencyLimiter>()
         .UseResponseCache<InMemoryResponseCache>()
         .UseExceptionObserver<RecordingExceptionObserver>()
         .UseExternalEventBridge<RecordingExternalEventBridge>()
         .AddGeneratedPipelineHandlers();

      await using var genericProvider = genericServices.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await Assert.That(genericProvider.GetRequiredService<ITokenAuthenticator>()).IsTypeOf<RejectAllTokenAuthenticator>();
      await Assert.That(genericProvider.GetRequiredService<IPipelineLocalizer>()).IsTypeOf<DictionaryPipelineLocalizer>();
      await Assert.That(genericProvider.GetRequiredService<IRateLimiter>()).IsTypeOf<FixedWindowRateLimiter>();
      await Assert.That(genericProvider.GetRequiredService<ITokenRevocationStore>()).IsTypeOf<InMemoryTokenRevocationStore>();
      await Assert.That(genericProvider.GetRequiredService<IIdempotencyStore>()).IsTypeOf<InMemoryIdempotencyStore>();
      await Assert.That(genericProvider.GetRequiredService<IConcurrencyLimiter>()).IsTypeOf<InMemoryConcurrencyLimiter>();
      await Assert.That(genericProvider.GetRequiredService<IResponseCache>()).IsTypeOf<InMemoryResponseCache>();
      await Assert.That(genericProvider.GetRequiredService<IPipelineExceptionObserver>()).IsTypeOf<RecordingExceptionObserver>();
      await Assert.That(genericProvider.GetRequiredService<IExternalEventBridge>()).IsTypeOf<RecordingExternalEventBridge>();
   }

   [Test]
   [MatrixDataSource]
   public async Task ProtectedCommandPairwiseMatrixCoversAuthValidationAndLanguage(
      [Matrix("none", "invalid", "wrong-role", "wrong-scope", "valid")] string authMode,
      [Matrix(0, 5)] int amount,
      [Matrix("en", "de", "es")] string language)
   {
      var clock = new ManualTimeProvider();
      var services = new ServiceCollection();

      services
         .AddBeskarPipelines()
         .UseTimeProvider(clock)
         .UseLocalization(o => o.SupportedLanguages = ["en", "de", "es"])
         .UseHmacAuthentication(o => o.SecretKey = "pairwise-matrix-secret-32-bytes!")
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var exp = clock.GetUtcNow().AddHours(1);

      var transport = new InMemoryTransportContext().WithMetadata("Accept-Language", language);

      switch (authMode)
      {
         case "invalid":
            transport.WithMetadata("Authorization", "Bearer malformed.token");
            break;

         case "wrong-role":
            transport.WithMetadata("Authorization", $"Bearer {auth.IssueToken(new PipelinePrincipal("u1", "U", "t1", ["guest"], ["orders:write"], exp))}");
            break;

         case "wrong-scope":
            transport.WithMetadata("Authorization", $"Bearer {auth.IssueToken(new PipelinePrincipal("u1", "U", "t1", ["admin"], ["orders:read"], exp))}");
            break;

         case "valid":
            transport.WithMetadata("Authorization", $"Bearer {auth.IssueToken(new PipelinePrincipal("u1", "U", "t1", ["admin"], ["orders:write"], exp))}");
            break;
      }

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var res = await dispatcher.SendAsync(new TestProtectedCommand(amount), transport);

      await Assert.That(transport.ResponseMetadata["Content-Language"]).IsEqualTo(language);

      if (amount <= 0)
      {
         await Assert.That(res.Error.Kind).IsEqualTo(PipelineErrorKind.Validation);
      }
      else if (authMode is "none" or "invalid")
      {
         await Assert.That(res.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
      }
      else if (authMode is "wrong-role" or "wrong-scope")
      {
         await Assert.That(res.Error.Kind).IsEqualTo(PipelineErrorKind.Forbidden);
      }
      else
      {
         await Assert.That(res.IsSuccess).IsTrue();
      }
   }
}
