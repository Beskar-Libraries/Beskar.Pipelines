using System.Collections.Concurrent;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.RateLimiting;

/// <summary>
/// Allocation-free, strictly memory-bounded fixed-window rate limiter keyed by <see cref="RateLimitKey"/> with injected <see cref="TimeProvider"/>.
/// </summary>
public sealed class FixedWindowRateLimiter : IRateLimiter
{
   private readonly ConcurrentDictionary<RateLimitKey, FixedWindowBucket> _buckets = new();
   private readonly TimeProvider _timeProvider;
   private readonly int _maxTrackedKeys;

   /// <summary>Initializes a new <see cref="FixedWindowRateLimiter"/>.</summary>
   public FixedWindowRateLimiter(TimeProvider? timeProvider = null, int maxTrackedKeys = 100_000)
   {
      _timeProvider = timeProvider ?? TimeProvider.System;
      _maxTrackedKeys = Math.Max(64, maxTrackedKeys);
   }

   /// <summary>Current approximate number of tracked partition buckets.</summary>
   public int TrackedKeyCount => _buckets.Count;

   /// <inheritdoc />
   public bool TryAcquire(
      string bucket,
      string partitionKey,
      int permits,
      int windowSeconds,
      out int remaining,
      out int retryAfterSeconds)
   {
      var key = new RateLimitKey(bucket, partitionKey);
      var nowSeconds = _timeProvider.GetUtcNow().ToUnixTimeSeconds();

      if (!_buckets.TryGetValue(key, out var state))
      {
         if (_buckets.Count >= _maxTrackedKeys)
         {
            PruneOrEvict(nowSeconds);
         }

         state = _buckets.GetOrAdd(key, static _ => new FixedWindowBucket());
      }

      return state.TryAcquire(nowSeconds, Math.Max(1, permits), Math.Max(1, windowSeconds), out remaining, out retryAfterSeconds);
   }

   private void PruneOrEvict(long nowSeconds)
   {
      foreach (var pair in _buckets)
      {
         if (pair.Value.IsExpired(nowSeconds))
         {
            _buckets.TryRemove(pair);
         }
      }

      if (_buckets.Count < _maxTrackedKeys)
      {
         return;
      }

      var targetEvictions = Math.Max(1, _maxTrackedKeys / 8);
      var evicted = 0;

      foreach (var pair in _buckets)
      {
         if (_buckets.TryRemove(pair))
         {
            evicted++;

            if (evicted >= targetEvictions)
            {
               break;
            }
         }
      }
   }
}
