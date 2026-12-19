using System.Globalization;
using Beskar.Pipelines.Caching;
using Beskar.Pipelines.Concurrency;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Idempotency;
using Beskar.Pipelines.RateLimiting;
using Beskar.Pipelines.Tests.Fixtures;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class RateLimitConcurrencyCacheTests
{
   [Test]
   public async Task FixedWindowRateLimiterEnforcesPermitsResetsWindowAndIsolatesPartitions()
   {
      var clock = new ManualTimeProvider();
      var limiter = new FixedWindowRateLimiter(clock, 128);

      await Assert.That(limiter.TryAcquire("orders", "tenantA:u1", 2, 60, out var rem1, out _)).IsTrue();
      await Assert.That(rem1).IsEqualTo(1);
      await Assert.That(limiter.TryAcquire("orders", "tenantA:u1", 2, 60, out var rem2, out _)).IsTrue();
      await Assert.That(rem2).IsEqualTo(0);
      await Assert.That(limiter.TryAcquire("orders", "tenantA:u1", 2, 60, out _, out var retryAfter)).IsFalse();
      await Assert.That(retryAfter).IsGreaterThan(0);

      await Assert.That(limiter.TryAcquire("orders", "tenantB:u1", 2, 60, out _, out _)).IsTrue();

      clock.Advance(TimeSpan.FromSeconds(61));

      await Assert.That(limiter.TryAcquire("orders", "tenantA:u1", 2, 60, out var remAfterReset, out _)).IsTrue();
      await Assert.That(remAfterReset).IsEqualTo(1);
   }

   [Test]
   public async Task FixedWindowRateLimiterBoundsMemoryUnderKeyFlood()
   {
      var clock = new ManualTimeProvider();
      var limiter = new FixedWindowRateLimiter(clock, 64);

      for (var i = 0; i < 300; i++)
      {
         limiter.TryAcquire("flood", string.Create(CultureInfo.InvariantCulture, $"k-{i}"), 5, 10, out _, out _);
      }

      clock.Advance(TimeSpan.FromSeconds(20));

      await Assert.That(limiter.TryAcquire("flood", "fresh-key", 5, 10, out _, out _)).IsTrue();
   }

   [Test]
   public async Task ConcurrencyLimiterEnforcesBulkheadAndHandlesConcurrentTraffic()
   {
      var limiter = new InMemoryConcurrencyLimiter();

      await Assert.That(limiter.TryEnter("b1", 2)).IsTrue();
      await Assert.That(limiter.TryEnter("b1", 2)).IsTrue();
      await Assert.That(limiter.TryEnter("b1", 2)).IsFalse();

      limiter.Exit("b1");

      await Assert.That(limiter.TryEnter("b1", 2)).IsTrue();

      limiter.Exit("b1");
      limiter.Exit("b1");

      var maxObserved = 0;
      var current = 0;

      await Parallel.ForEachAsync(Enumerable.Range(0, 64), async (_, _) =>
      {
         if (limiter.TryEnter("stress", 4))
         {
            try
            {
               var active = Interlocked.Increment(ref current);
               int snapshot;

               do
               {
                  snapshot = Volatile.Read(ref maxObserved);
               }
               while (active > snapshot && Interlocked.CompareExchange(ref maxObserved, active, snapshot) != snapshot);

               await Task.Yield();
            }
            finally
            {
               Interlocked.Decrement(ref current);
               limiter.Exit("stress");
            }
         }
      });

      await Assert.That(maxObserved).IsLessThanOrEqualTo(4);
      await Assert.That(current).IsEqualTo(0);
   }

   [Test]
   public async Task ResponseCacheExpiresEntriesAndEnforcesCapacityBound()
   {
      var clock = new ManualTimeProvider();
      var cache = new InMemoryResponseCache(clock, maxEntries: 8);

      cache.Set("k1", "v1", TimeSpan.FromSeconds(30));

      await Assert.That(cache.TryGet<string>("k1", out var hit)).IsTrue();
      await Assert.That(hit).IsEqualTo("v1");

      clock.Advance(TimeSpan.FromSeconds(31));

      await Assert.That(cache.TryGet<string>("k1", out _)).IsFalse();

      for (var i = 0; i < 20; i++)
      {
         cache.Set(string.Create(CultureInfo.InvariantCulture, $"cap-{i}"), i, TimeSpan.FromMinutes(5));
      }

      await Assert.That(cache.TryGet<int>("cap-19", out var last)).IsTrue();
      await Assert.That(last).IsEqualTo(19);
   }

   [Test]
   public async Task IdempotencyStoreHandlesAcquireInProgressReplayAbandonAndExpiry()
   {
      var clock = new ManualTimeProvider();
      var store = new InMemoryIdempotencyStore(clock, maxEntries: 32);

      var first = store.TryAcquire<int>("idem-1", TimeSpan.FromSeconds(30), out _);
      var concurrent = store.TryAcquire<int>("idem-1", TimeSpan.FromSeconds(30), out _);

      await Assert.That(first).IsEqualTo(IdempotencyAcquireResult.Acquired);
      await Assert.That(concurrent).IsEqualTo(IdempotencyAcquireResult.InProgress);

      store.Complete("idem-1", 42, TimeSpan.FromSeconds(30));

      var replay = store.TryAcquire<int>("idem-1", TimeSpan.FromSeconds(30), out var cached);

      await Assert.That(replay).IsEqualTo(IdempotencyAcquireResult.Replayed);
      await Assert.That(cached).IsEqualTo(42);

      clock.Advance(TimeSpan.FromSeconds(31));

      var afterExpiry = store.TryAcquire<int>("idem-1", TimeSpan.FromSeconds(30), out _);

      await Assert.That(afterExpiry).IsEqualTo(IdempotencyAcquireResult.Acquired);

      store.Abandon("idem-1");

      var afterAbandon = store.TryAcquire<int>("idem-1", TimeSpan.FromSeconds(30), out _);

      await Assert.That(afterAbandon).IsEqualTo(IdempotencyAcquireResult.Acquired);
   }

   [Test]
   public async Task FixedWindowRateLimiterPreservesExhaustedBucketsAndFailsClosedUnderFlood()
   {
      var clock = new ManualTimeProvider();
      var limiter = new FixedWindowRateLimiter(clock, maxTrackedKeys: 64);

      await Assert.That(limiter.TryAcquire("login", "attacker", 1, 60, out _, out _)).IsTrue();
      await Assert.That(limiter.TryAcquire("login", "attacker", 1, 60, out _, out _)).IsFalse();

      for (var i = 0; i < 200; i++)
      {
         limiter.TryAcquire("login", string.Create(CultureInfo.InvariantCulture, $"normal-{i}"), 5, 60, out _, out _);
      }

      await Assert.That(limiter.TryAcquire("login", "attacker", 1, 60, out _, out _)).IsFalse();

      var saturated = new FixedWindowRateLimiter(clock, maxTrackedKeys: 64);

      for (var i = 0; i < 64; i++)
      {
         await Assert.That(saturated.TryAcquire("tight", string.Create(CultureInfo.InvariantCulture, $"ex-{i}"), 1, 60, out _, out _)).IsTrue();
      }

      var overflowAllowed = saturated.TryAcquire("tight", "ex-overflow", 1, 60, out var rem, out var retryAfter);

      await Assert.That(overflowAllowed).IsFalse();
      await Assert.That(rem).IsEqualTo(0);
      await Assert.That(retryAfter).IsGreaterThanOrEqualTo(1);
      await Assert.That(saturated.TrackedKeyCount).IsLessThanOrEqualTo(64);
      await Assert.That(saturated.TryAcquire("tight", "ex-0", 1, 60, out _, out _)).IsFalse();

      clock.Advance(TimeSpan.FromSeconds(61));

      await Assert.That(saturated.TryAcquire("tight", "ex-overflow", 1, 60, out _, out _)).IsTrue();
   }

   [Test]
   public async Task IdempotencyStoreLeaseTokenPreventsStaleCompleteAndAbandonFromStealingActiveClaim()
   {
      var clock = new ManualTimeProvider();
      var store = new InMemoryIdempotencyStore(clock, maxEntries: 64);

      var r1 = store.TryAcquire<string>("k-race", TimeSpan.FromSeconds(10), "fp-a", out var lease1, out _);
      await Assert.That(r1).IsEqualTo(IdempotencyAcquireResult.Acquired);

      clock.Advance(TimeSpan.FromSeconds(11));

      var r2 = store.TryAcquire<string>("k-race", TimeSpan.FromSeconds(30), "fp-a", out var lease2, out _);
      await Assert.That(r2).IsEqualTo(IdempotencyAcquireResult.Acquired);
      await Assert.That(lease2).IsNotEqualTo(lease1);

      store.Abandon("k-race", lease1);

      var stillInProgress = store.TryAcquire<string>("k-race", TimeSpan.FromSeconds(30), "fp-a", out _, out _);
      await Assert.That(stillInProgress).IsEqualTo(IdempotencyAcquireResult.InProgress);

      store.Complete("k-race", lease1, "stale-result", TimeSpan.FromSeconds(30));

      var stillInProgressAfterStaleComplete = store.TryAcquire<string>("k-race", TimeSpan.FromSeconds(30), "fp-a", out _, out _);
      await Assert.That(stillInProgressAfterStaleComplete).IsEqualTo(IdempotencyAcquireResult.InProgress);

      store.Complete("k-race", lease2, "fresh-result", TimeSpan.FromSeconds(30));

      var replayed = store.TryAcquire<string>("k-race", TimeSpan.FromSeconds(30), "fp-a", out _, out var cached);
      await Assert.That(replayed).IsEqualTo(IdempotencyAcquireResult.Replayed);
      await Assert.That(cached).IsEqualTo("fresh-result");

      var mismatch = store.TryAcquire<string>("k-race", TimeSpan.FromSeconds(30), "fp-b", out _, out _);
      await Assert.That(mismatch).IsEqualTo(IdempotencyAcquireResult.PayloadMismatch);
   }
}
