using System.Globalization;
using System.IO.Pipelines;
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

public sealed class ConcurrencyStressAndBoundsTests
{
   [Test]
   public async Task ParallelRequestsAcrossPooledContextsNeverBleedState()
   {
      var clock = new ManualTimeProvider();
      var services = new ServiceCollection();

      services
         .AddBeskarPipelines(o => o.MaxPooledContexts = 8)
         .UseTimeProvider(clock)
         .UseLocalization(o => o.SupportedLanguages = ["en", "de", "es"])
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      string[] langs = ["en", "de", "es"];

      await Parallel.ForEachAsync(Enumerable.Range(0, 64), async (i, ct) =>
      {
         await using var scope = provider.CreateAsyncScope();
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
         var expectedLang = langs[i % langs.Length];
         var corr = string.Create(CultureInfo.InvariantCulture, $"corr-{i}");
         var transport = new InMemoryTransportContext(correlationId: corr)
            .WithMetadata("Accept-Language", expectedLang);

         var result = await dispatcher.SendAsync(new TestAnonymousCommand(string.Create(CultureInfo.InvariantCulture, $"m{i}")), transport, ct);

         if (!result.IsSuccess || result.Value != string.Create(CultureInfo.InvariantCulture, $"anon:m{i}:{expectedLang}"))
         {
            throw new InvalidOperationException($"State bleed detected for {i}: got '{result.Value}'");
         }

         if (transport.ResponseMetadata["X-Correlation-Id"] != corr)
         {
            throw new InvalidOperationException($"Correlation bleed for {i}");
         }
      });
   }

   [Test]
   public async Task PipelineContextItemsResetDropsOversizedDictionaryAndHandlesRemove()
   {
      var ctx = new PipelineContext();
      ctx.Initialize(new InMemoryTransportContext(), 10);

      for (var i = 0; i < 20; i++)
      {
         ctx.SetItem(string.Create(CultureInfo.InvariantCulture, $"k{i}"), i);
      }

      await Assert.That(ctx.TryGetItem<int>("k19", out var v19) && v19 == 19).IsTrue();
      await Assert.That(ctx.RemoveItem("k19")).IsTrue();
      await Assert.That(ctx.TryGetItem<int>("k19", out _)).IsFalse();

      await Assert.That(ctx.TryReset()).IsTrue();
      await Assert.That(ctx.TryReset()).IsFalse();
      await Assert.That(ctx.TryGetItem<int>("k0", out _)).IsFalse();
      await Assert.That(() => ctx.Transport).Throws<InvalidOperationException>();
   }

   [Test]
   public async Task AcceptLanguageParserHandlesMalformedQualityValuesAndWildcards()
   {
      string[] supported = ["en", "de", "es"];

      await Assert.That(AcceptLanguageParser.Negotiate("de;q=abc, es;q=0.8", supported)).IsEqualTo("es");
      await Assert.That(AcceptLanguageParser.Negotiate("de;q=1.5, en;q=0.5", supported)).IsEqualTo("en");
      await Assert.That(AcceptLanguageParser.Negotiate("de;q=-0.2, es;q=0.4", supported)).IsEqualTo("es");
      await Assert.That(AcceptLanguageParser.Negotiate("   ,  ;q=0.9,  de-AT  ", supported)).IsEqualTo("de");
      await Assert.That(AcceptLanguageParser.Negotiate("*", supported)).IsNull();
      await Assert.That(AcceptLanguageParser.Negotiate("*, de;q=0.5", supported)).IsEqualTo("de");
      await Assert.That(AcceptLanguageParser.Negotiate("de;q=0, es;q=0.1", supported)).IsEqualTo("es");
   }

   [Test]
   public async Task ResponseCacheHandlesTypeMismatchAndEvictionAndTokenRevocationPrunesAndCaps()
   {
      var clock = new ManualTimeProvider();
      var cache = new InMemoryResponseCache(clock, maxEntries: 64);

      cache.Set("typed-key", "a-string", TimeSpan.FromMinutes(5));

      await Assert.That(cache.TryGet<int>("typed-key", out _)).IsFalse();
      await Assert.That(cache.TryGet<string>("typed-key", out var strVal) && strVal == "a-string").IsTrue();

      for (var i = 0; i < 90; i++)
      {
         cache.Set(string.Create(CultureInfo.InvariantCulture, $"cap-{i}"), i, TimeSpan.FromMinutes(5));
      }

      await Assert.That(cache.Count).IsLessThanOrEqualTo(64);

      var revocations = new InMemoryTokenRevocationStore(clock, pruneThreshold: 64, maxEntries: 64);

      revocations.Revoke("already-expired", clock.GetUtcNow().AddSeconds(-1));
      revocations.Revoke("   ", clock.GetUtcNow().AddHours(1));

      await Assert.That(revocations.IsRevoked("already-expired")).IsFalse();
      await Assert.That(revocations.IsRevoked("   ")).IsFalse();

      for (var i = 0; i < 80; i++)
      {
         revocations.Revoke(string.Create(CultureInfo.InvariantCulture, $"exp-{i}"), clock.GetUtcNow().AddSeconds(10));
      }

      clock.Advance(TimeSpan.FromSeconds(15));
      revocations.Revoke("fresh-trigger", clock.GetUtcNow().AddMinutes(10));

      await Assert.That(revocations.IsRevoked("exp-0")).IsFalse();
      await Assert.That(revocations.IsRevoked("fresh-trigger")).IsTrue();

      for (var i = 0; i < 90; i++)
      {
         revocations.Revoke(string.Create(CultureInfo.InvariantCulture, $"active-{i}"), clock.GetUtcNow().AddMinutes(1 + i));
      }

      await Assert.That(revocations.Count).IsLessThanOrEqualTo(64);
      await Assert.That(revocations.IsRevoked("active-89")).IsTrue();
   }

   [Test]
   public async Task IdempotencyStoreAndRateLimiterRespectMemoryBoundsAndTypeSafety()
   {
      var clock = new ManualTimeProvider();
      var store = new InMemoryIdempotencyStore(clock, maxEntries: 64);

      await Assert.That(store.TryAcquire<string>("in-flight-protected", TimeSpan.FromMinutes(5), out _))
         .IsEqualTo(IdempotencyAcquireResult.Acquired);

      for (var i = 0; i < 80; i++)
      {
         var key = string.Create(CultureInfo.InvariantCulture, $"k-{i}");
         store.Complete(key, i, TimeSpan.FromMinutes(5));
      }

      await Assert.That(store.Count).IsLessThanOrEqualTo(72);
      await Assert.That(store.TryAcquire<string>("in-flight-protected", TimeSpan.FromMinutes(5), out _))
         .IsEqualTo(IdempotencyAcquireResult.InProgress);

      store.Complete("mismatch-key", "string-value", TimeSpan.FromMinutes(5));
      await Assert.That(store.TryAcquire<int>("mismatch-key", TimeSpan.FromMinutes(5), out _))
         .IsEqualTo(IdempotencyAcquireResult.Acquired);

      var limiter = new FixedWindowRateLimiter(clock, maxTrackedKeys: 64);

      for (var i = 0; i < 80; i++)
      {
         limiter.TryAcquire("b", string.Create(CultureInfo.InvariantCulture, $"p-{i}"), 2, 10, out _, out _);
      }

      await Assert.That(limiter.TrackedKeyCount).IsLessThanOrEqualTo(72);

      var ok1 = limiter.TryAcquire("w", "u1", 1, 10, out var rem1, out _);
      var denied = limiter.TryAcquire("w", "u1", 1, 10, out _, out var retryAfter);

      await Assert.That(ok1).IsTrue();
      await Assert.That(rem1).IsEqualTo(0);
      await Assert.That(denied).IsFalse();
      await Assert.That(retryAfter).IsGreaterThanOrEqualTo(1);

      clock.Advance(TimeSpan.FromSeconds(11));

      var resetOk = limiter.TryAcquire("w", "u1", 1, 10, out _, out _);
      await Assert.That(resetOk).IsTrue();
   }

   [Test]
   public async Task RawHttpAndWebSocketTransportsResetCleanlyAndCombineCookies()
   {
      var raw = new RawHttpTransportContext("127.0.0.1", "c-1")
         .AppendHeader("Cookie", "a=1")
         .AppendHeader("Cookie", "b=2")
         .AppendHeader("Accept", "application/json")
         .AppendHeader("Accept", "text/plain");

      await Assert.That(raw.TryGetFeature<IInputPipeTransport>(out _)).IsFalse();
      await Assert.That(raw.TryGetFeature<IOutputPipeTransport>(out _)).IsFalse();
      await Assert.That(raw.TryGetCookie("a", out var a) && a == "1").IsTrue();
      await Assert.That(raw.TryGetCookie("b", out var b) && b == "2").IsTrue();
      await Assert.That(raw.TryGetMetadata("Accept", out var acc) && acc == "application/json, text/plain").IsTrue();

      var pipe = new Pipe();
      raw.WithInputPipe(pipe.Reader, "application/octet-stream", 42).WithOutputPipe(pipe.Writer);

      await Assert.That(raw.TryGetFeature<IInputPipeTransport>(out _)).IsTrue();
      await Assert.That(raw.TryGetFeature<IOutputPipeTransport>(out _)).IsTrue();

      raw.Reset("10.0.0.2", "c-2");

      await Assert.That(raw.TryGetFeature<IInputPipeTransport>(out _)).IsFalse();
      await Assert.That(raw.TryGetFeature<IOutputPipeTransport>(out _)).IsFalse();
      await Assert.That(raw.TryGetCookie("a", out _)).IsFalse();
      await Assert.That(raw.RemoteAddress).IsEqualTo("10.0.0.2");

      var ws = new WebSocketTransportContext("10.0.0.3", "ws-1");
      await Assert.That(ws.TryGetFeature<IInputPipeTransport>(out _)).IsFalse();
      await Assert.That(ws.TryGetFeature<IStreamPushTransport>(out _)).IsTrue();
      byte[] frameBytes = [1, 2, 3];
      await ws.PushAsync("evt", frameBytes);
      await Assert.That(ws.PushedFrames.Count).IsEqualTo(1);

      ws.Reset("10.0.0.4", "ws-2");
      await Assert.That(ws.PushedFrames.Count).IsEqualTo(0);
   }

   [Test]
   public async Task ConcurrencyLimiterExtraExitNeverUnderflowsAndExceptionStageDistinguishesCallerCancel()
   {
      var limiter = new InMemoryConcurrencyLimiter();

      limiter.Exit("never-entered");
      await Assert.That(limiter.TryEnter("b1", 1)).IsTrue();
      await Assert.That(limiter.TryEnter("b1", 1)).IsFalse();

      limiter.Exit("b1");
      limiter.Exit("b1");
      limiter.Exit("b1");

      await Assert.That(limiter.TryEnter("b1", 1)).IsTrue();
      await Assert.That(limiter.TryEnter("b1", 1)).IsFalse();
      limiter.Exit("b1");

      var services = new ServiceCollection();
      services.AddBeskarPipelines().AddGeneratedPipelineHandlers();
      await using var provider = services.BuildServiceProvider();
      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      using var cts = new CancellationTokenSource();
      cts.Cancel();

      await Assert.That(async () =>
         await dispatcher.SendAsync(new TestSlowCommand(new TaskCompletionSource()), new InMemoryTransportContext(), cts.Token))
         .Throws<OperationCanceledException>();
   }

   [Test]
   public async Task TokenRevocationStoreEnforcesMaxEntriesSoonestEvictionAndPreventsTtlDowngrade()
   {
      var clock = new ManualTimeProvider();
      var store = new InMemoryTokenRevocationStore(clock, pruneThreshold: 1024, maxEntries: 64);

      store.Revoke("sub-second", clock.GetUtcNow().AddMilliseconds(500));
      await Assert.That(store.IsRevoked("sub-second")).IsTrue();

      store.Revoke("long-lived", clock.GetUtcNow().AddHours(4));
      store.Revoke("long-lived", clock.GetUtcNow().AddSeconds(10));

      clock.Advance(TimeSpan.FromSeconds(20));
      await Assert.That(store.IsRevoked("long-lived")).IsTrue();

      for (var i = 0; i < 80; i++)
      {
         store.Revoke(
            string.Create(CultureInfo.InvariantCulture, $"tok-{i}"),
            clock.GetUtcNow().AddMinutes(1 + i));
      }

      await Assert.That(store.Count).IsLessThanOrEqualTo(72);
      await Assert.That(store.EvictedActiveCount).IsGreaterThan(0);
      await Assert.That(store.IsRevoked("long-lived")).IsTrue();
      await Assert.That(store.IsRevoked("tok-79")).IsTrue();
   }
}
