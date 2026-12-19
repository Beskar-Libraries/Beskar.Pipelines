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
   private int _pruning;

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
      var clampedPermits = Math.Max(1, permits);
      var clampedWindow = Math.Max(1, windowSeconds);
      var key = new RateLimitKey(bucket, partitionKey);
      var nowSeconds = _timeProvider.GetUtcNow().ToUnixTimeSeconds();

      while (true)
      {
         if (!_buckets.TryGetValue(key, out var state))
         {
            if (_buckets.Count >= _maxTrackedKeys)
            {
               var pruned = TryPruneOrEvict(nowSeconds);

               if ((pruned && _buckets.Count >= _maxTrackedKeys)
                  || _buckets.Count >= _maxTrackedKeys + Math.Max(8, _maxTrackedKeys / 8))
               {
                  remaining = 0;
                  retryAfterSeconds = clampedWindow;
                  return false;
               }
            }

            state = _buckets.GetOrAdd(key, static _ => new FixedWindowBucket());
         }

         var acquired = state.TryAcquire(nowSeconds, clampedPermits, clampedWindow, out var wasRemoved, out remaining, out retryAfterSeconds);

         if (!wasRemoved)
         {
            return acquired;
         }

         _buckets.TryRemove(new KeyValuePair<RateLimitKey, FixedWindowBucket>(key, state));
      }
   }

   private bool TryPruneOrEvict(long nowSeconds)
   {
      if (Interlocked.CompareExchange(ref _pruning, 1, 0) != 0)
      {
         return false;
      }

      try
      {
         foreach (var pair in _buckets)
         {
            if (pair.Value.TryMarkRemovedIfExpired(nowSeconds))
            {
               _buckets.TryRemove(pair);
            }
         }

         if (_buckets.Count < _maxTrackedKeys)
         {
            return true;
         }

         var targetEvictions = Math.Max(1, _maxTrackedKeys / 8);
         var evicted = 0;

         foreach (var pair in _buckets)
         {
            if (pair.Value.TryMarkRemovedIfNotExhausted(nowSeconds))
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

         return true;
      }
      finally
      {
         Volatile.Write(ref _pruning, 0);
      }
   }
}
