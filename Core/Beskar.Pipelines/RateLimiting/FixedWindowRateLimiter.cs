using System.Collections.Concurrent;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.RateLimiting;

/// <summary>
/// Allocation-free, strictly memory-bounded fixed-window rate limiter keyed by <see cref="RateLimitKey"/> with injected <see cref="TimeProvider"/>.
/// </summary>
public sealed class FixedWindowRateLimiter : IRateLimiter
{
   private readonly ConcurrentDictionary<RateLimitKey, FixedWindowBucket> _buckets = new();
   private readonly Lock _pruneLock = new();
   private readonly TimeProvider _timeProvider;
   private readonly int _maxTrackedKeys;

   private long _nextAllowedScanTicks;
   private string? _saturatedDominantBucket;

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
      var nowTicks = _timeProvider.GetUtcNow().UtcTicks;

      while (true)
      {
         if (!_buckets.TryGetValue(key, out var state))
         {
            if (_buckets.Count >= _maxTrackedKeys)
            {
               if (!TryMakeRoom(bucket, nowTicks))
               {
                  remaining = 0;
                  retryAfterSeconds = clampedWindow;
                  return false;
               }
            }

            state = _buckets.GetOrAdd(key, static _ => new FixedWindowBucket());
         }

         var acquired = state.TryAcquire(nowTicks, clampedPermits, clampedWindow, out var wasRemoved, out remaining, out retryAfterSeconds);

         if (!wasRemoved)
         {
            return acquired;
         }

         _buckets.TryRemove(new KeyValuePair<RateLimitKey, FixedWindowBucket>(key, state));
      }
   }

   private bool TryMakeRoom(string incomingBucket, long nowTicks)
   {
      var nextScan = Volatile.Read(ref _nextAllowedScanTicks);

      if (nowTicks < nextScan
         && _buckets.Count >= _maxTrackedKeys
         && string.Equals(Volatile.Read(ref _saturatedDominantBucket), incomingBucket, StringComparison.Ordinal))
      {
         return false;
      }

      lock (_pruneLock)
      {
         if (_buckets.Count < _maxTrackedKeys)
         {
            return true;
         }

         nextScan = Volatile.Read(ref _nextAllowedScanTicks);

         if (nowTicks < nextScan
            && string.Equals(_saturatedDominantBucket, incomingBucket, StringComparison.Ordinal))
         {
            return false;
         }

         var earliestExpiryTicks = long.MaxValue;
         Dictionary<string, int>? bucketCounts = null;

         foreach (var pair in _buckets)
         {
            if (pair.Value.TryMarkRemovedIfExpired(nowTicks, out var expTicks))
            {
               _buckets.TryRemove(pair);
            }
            else
            {
               if (expTicks < earliestExpiryTicks)
               {
                  earliestExpiryTicks = expTicks;
               }

               bucketCounts ??= new Dictionary<string, int>(StringComparer.Ordinal);
               bucketCounts[pair.Key.Bucket] = bucketCounts.GetValueOrDefault(pair.Key.Bucket) + 1;
            }
         }

         if (_buckets.Count < _maxTrackedKeys)
         {
            Volatile.Write(ref _nextAllowedScanTicks, 0);
            Volatile.Write(ref _saturatedDominantBucket, null);
            return true;
         }

         var targetEvictions = Math.Max(1, _maxTrackedKeys / 8);
         var evicted = 0;

         foreach (var pair in _buckets)
         {
            if (pair.Value.TryMarkRemovedIfNotExhausted(nowTicks))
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

         if (_buckets.Count < _maxTrackedKeys)
         {
            Volatile.Write(ref _nextAllowedScanTicks, 0);
            Volatile.Write(ref _saturatedDominantBucket, null);
            return true;
         }

         string? dominantBucket = null;
         var dominantCount = 0;

         if (bucketCounts is not null)
         {
            foreach (var bc in bucketCounts)
            {
               if (bc.Value > dominantCount)
               {
                  dominantCount = bc.Value;
                  dominantBucket = bc.Key;
               }
            }
         }

         if (dominantBucket is not null
            && dominantCount > _maxTrackedKeys / 2
            && !string.Equals(dominantBucket, incomingBucket, StringComparison.Ordinal))
         {
            var isolatedEvictions = Math.Max(1, _maxTrackedKeys / 16);
            var isolatedEvicted = 0;

            foreach (var pair in _buckets)
            {
               if (string.Equals(pair.Key.Bucket, dominantBucket, StringComparison.Ordinal)
                  && pair.Value.TryForceMarkRemoved()
                  && _buckets.TryRemove(pair))
               {
                  isolatedEvicted++;

                  if (isolatedEvicted >= isolatedEvictions)
                  {
                     break;
                  }
               }
            }

            if (_buckets.Count < _maxTrackedKeys)
            {
               Volatile.Write(ref _nextAllowedScanTicks, 0);
               Volatile.Write(ref _saturatedDominantBucket, null);
               return true;
            }
         }

         var cooldownCap = nowTicks <= DateTimeOffset.MaxValue.UtcTicks - TimeSpan.TicksPerSecond
            ? nowTicks + TimeSpan.TicksPerSecond
            : DateTimeOffset.MaxValue.UtcTicks;

         Volatile.Write(ref _nextAllowedScanTicks, Math.Min(earliestExpiryTicks, cooldownCap));
         Volatile.Write(ref _saturatedDominantBucket, dominantBucket);
         return false;
      }
   }
}
