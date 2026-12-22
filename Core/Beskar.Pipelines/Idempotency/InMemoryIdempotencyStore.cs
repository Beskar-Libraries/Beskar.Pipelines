using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Idempotency;

/// <summary>
/// Thread-safe, strictly memory-bounded in-memory idempotency store preventing duplicate command execution on retries.
/// </summary>
public sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
   private readonly ConcurrentDictionary<string, IdempotencyEntry> _entries = new(StringComparer.Ordinal);
   private readonly Lock _pruneLock = new();
   private readonly TimeProvider _timeProvider;
   private readonly int _maxEntries;
   private long _nextLeaseToken;

   /// <summary>Initializes a new <see cref="InMemoryIdempotencyStore"/>.</summary>
   public InMemoryIdempotencyStore(TimeProvider? timeProvider = null, int maxEntries = 50_000)
   {
      _timeProvider = timeProvider ?? TimeProvider.System;
      _maxEntries = Math.Max(64, maxEntries);
   }

   /// <summary>Current approximate number of tracked idempotency entries.</summary>
   public int Count => _entries.Count;

   /// <inheritdoc />
   public IdempotencyAcquireResult TryAcquire<TResponse>(
      string key,
      TimeSpan ttl,
      [MaybeNull] out TResponse cachedResponse)
      => TryAcquire(key, ttl, requestFingerprint: null, out _, out cachedResponse);

   /// <inheritdoc />
   public IdempotencyAcquireResult TryAcquire<TResponse>(
      string key,
      TimeSpan ttl,
      string? requestFingerprint,
      out long leaseToken,
      [MaybeNull] out TResponse cachedResponse)
   {
      var nowTicks = _timeProvider.GetUtcNow().UtcTicks;
      var expTicks = ComputeExpiryTicks(nowTicks, ttl);

      if (_entries.Count >= _maxEntries && !_entries.ContainsKey(key))
      {
         PruneOrEvict(nowTicks);
      }

      while (true)
      {
         if (_entries.TryGetValue(key, out var existing))
         {
            lock (existing)
            {
               if (existing.IsRemoved)
               {
                  continue;
               }

               if (existing.ExpiresAtUtcTicks <= nowTicks)
               {
                  existing.IsRemoved = true;
                  _entries.TryRemove(new KeyValuePair<string, IdempotencyEntry>(key, existing));
                  continue;
               }

               if (requestFingerprint is not null
                  && existing.RequestFingerprint is not null
                  && !string.Equals(existing.RequestFingerprint, requestFingerprint, StringComparison.Ordinal))
               {
                  leaseToken = 0;
                  cachedResponse = default;
                  return IdempotencyAcquireResult.PayloadMismatch;
               }

               if (!existing.IsCompleted)
               {
                  leaseToken = 0;
                  cachedResponse = default;
                  return IdempotencyAcquireResult.InProgress;
               }

               if (existing.CachedResponse is TResponse typed)
               {
                  leaseToken = 0;
                  cachedResponse = typed;
                  return IdempotencyAcquireResult.Replayed;
               }

               if (existing.CachedResponse is null && default(TResponse) is null)
               {
                  leaseToken = 0;
                  cachedResponse = default;
                  return IdempotencyAcquireResult.Replayed;
               }

               existing.IsRemoved = true;
               _entries.TryRemove(new KeyValuePair<string, IdempotencyEntry>(key, existing));
               continue;
            }
         }

         var token = Interlocked.Increment(ref _nextLeaseToken);
         var fresh = new IdempotencyEntry
         {
            LeaseToken = token,
            RequestFingerprint = requestFingerprint,
            IsCompleted = false,
            ExpiresAtUtcTicks = expTicks
         };

         if (_entries.TryAdd(key, fresh))
         {
            leaseToken = token;
            cachedResponse = default;
            return IdempotencyAcquireResult.Acquired;
         }
      }
   }

   /// <inheritdoc />
   public void Complete<TResponse>(string key, TResponse response, TimeSpan ttl)
   {
      var nowTicks = _timeProvider.GetUtcNow().UtcTicks;
      var expTicks = ComputeExpiryTicks(nowTicks, ttl);

      while (true)
      {
         if (_entries.TryGetValue(key, out var existing))
         {
            lock (existing)
            {
               if (existing.IsRemoved)
               {
                  continue;
               }

               existing.CachedResponse = response;
               existing.ExpiresAtUtcTicks = expTicks;
               existing.IsCompleted = true;
               return;
            }
         }

         if (_entries.Count >= _maxEntries)
         {
            PruneOrEvict(nowTicks);
         }

         var fresh = new IdempotencyEntry
         {
            LeaseToken = Interlocked.Increment(ref _nextLeaseToken),
            IsCompleted = true,
            ExpiresAtUtcTicks = expTicks,
            CachedResponse = response
         };

         if (_entries.TryAdd(key, fresh))
         {
            return;
         }
      }
   }

   /// <inheritdoc />
   public void Complete<TResponse>(string key, long leaseToken, TResponse response, TimeSpan ttl)
   {
      if (!_entries.TryGetValue(key, out var existing))
      {
         return;
      }

      var nowTicks = _timeProvider.GetUtcNow().UtcTicks;
      var expTicks = ComputeExpiryTicks(nowTicks, ttl);

      lock (existing)
      {
         if (existing.IsRemoved || existing.LeaseToken != leaseToken)
         {
            return;
         }

         existing.CachedResponse = response;
         existing.ExpiresAtUtcTicks = expTicks;
         existing.IsCompleted = true;
      }
   }

   /// <inheritdoc />
   public void Abandon(string key)
   {
      if (_entries.TryGetValue(key, out var existing))
      {
         lock (existing)
         {
            if (!existing.IsRemoved && !existing.IsCompleted)
            {
               existing.IsRemoved = true;
               _entries.TryRemove(new KeyValuePair<string, IdempotencyEntry>(key, existing));
            }
         }
      }
   }

   /// <inheritdoc />
   public void Abandon(string key, long leaseToken)
   {
      if (_entries.TryGetValue(key, out var existing))
      {
         lock (existing)
         {
            if (!existing.IsRemoved && !existing.IsCompleted && existing.LeaseToken == leaseToken)
            {
               existing.IsRemoved = true;
               _entries.TryRemove(new KeyValuePair<string, IdempotencyEntry>(key, existing));
            }
         }
      }
   }

   private static long ComputeExpiryTicks(long nowTicks, TimeSpan ttl)
   {
      var clampedTicks = Math.Max(TimeSpan.TicksPerSecond, ttl.Ticks);
      return nowTicks > DateTimeOffset.MaxValue.UtcTicks - clampedTicks
         ? DateTimeOffset.MaxValue.UtcTicks
         : nowTicks + clampedTicks;
   }

   private void PruneOrEvict(long nowTicks)
   {
      lock (_pruneLock)
      {
         if (_entries.Count < _maxEntries)
         {
            return;
         }

         List<(KeyValuePair<string, IdempotencyEntry> Pair, long ExpiresAtTicks)>? completedCandidates = null;

         foreach (var pair in _entries)
         {
            lock (pair.Value)
            {
               if (pair.Value.IsRemoved)
               {
                  continue;
               }

               if (pair.Value.ExpiresAtUtcTicks <= nowTicks)
               {
                  pair.Value.IsRemoved = true;
                  _entries.TryRemove(pair);
                  continue;
               }

               if (pair.Value.IsCompleted)
               {
                  completedCandidates ??= [];
                  completedCandidates.Add((pair, pair.Value.ExpiresAtUtcTicks));
               }
            }
         }

         if (_entries.Count < _maxEntries || completedCandidates is null || completedCandidates.Count == 0)
         {
            return;
         }

         completedCandidates.Sort(static (a, b) => a.ExpiresAtTicks.CompareTo(b.ExpiresAtTicks));

         var targetEvictions = Math.Max(1, _maxEntries / 8);
         var evicted = 0;

         for (var i = 0; i < completedCandidates.Count && evicted < targetEvictions; i++)
         {
            var pair = completedCandidates[i].Pair;

            lock (pair.Value)
            {
               if (pair.Value.IsRemoved || !pair.Value.IsCompleted)
               {
                  continue;
               }

               pair.Value.IsRemoved = true;

               if (_entries.TryRemove(pair))
               {
                  evicted++;
               }
            }
         }
      }
   }
}
