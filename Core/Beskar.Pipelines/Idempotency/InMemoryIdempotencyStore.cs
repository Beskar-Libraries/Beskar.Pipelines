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
   private readonly TimeProvider _timeProvider;
   private readonly int _maxEntries;
   private long _nextLeaseToken;
   private int _pruning;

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
      var nowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
      var expUnix = nowUnix + Math.Max(1L, (long)ttl.TotalSeconds);

      if (_entries.Count >= _maxEntries && !_entries.ContainsKey(key))
      {
         PruneOrEvict(nowUnix);
      }

      while (true)
      {
         if (_entries.TryGetValue(key, out var existing))
         {
            lock (existing)
            {
               if (existing.ExpiresAtUnixSeconds <= nowUnix)
               {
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
            ExpiresAtUnixSeconds = expUnix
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
      var nowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
      var expUnix = nowUnix + Math.Max(1L, (long)ttl.TotalSeconds);

      if (_entries.TryGetValue(key, out var existing))
      {
         lock (existing)
         {
            existing.CachedResponse = response;
            existing.ExpiresAtUnixSeconds = expUnix;
            existing.IsCompleted = true;
         }
      }
      else
      {
         if (_entries.Count >= _maxEntries)
         {
            PruneOrEvict(nowUnix);
         }

         _entries[key] = new IdempotencyEntry
         {
            LeaseToken = Interlocked.Increment(ref _nextLeaseToken),
            IsCompleted = true,
            ExpiresAtUnixSeconds = expUnix,
            CachedResponse = response
         };
      }
   }

   /// <inheritdoc />
   public void Complete<TResponse>(string key, long leaseToken, TResponse response, TimeSpan ttl)
   {
      if (!_entries.TryGetValue(key, out var existing))
      {
         return;
      }

      var nowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
      var expUnix = nowUnix + Math.Max(1L, (long)ttl.TotalSeconds);

      lock (existing)
      {
         if (existing.LeaseToken != leaseToken)
         {
            return;
         }

         existing.CachedResponse = response;
         existing.ExpiresAtUnixSeconds = expUnix;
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
            if (!existing.IsCompleted)
            {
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
            if (!existing.IsCompleted && existing.LeaseToken == leaseToken)
            {
               _entries.TryRemove(new KeyValuePair<string, IdempotencyEntry>(key, existing));
            }
         }
      }
   }

   private void PruneOrEvict(long nowUnix)
   {
      if (Interlocked.CompareExchange(ref _pruning, 1, 0) != 0)
      {
         return;
      }

      try
      {
         foreach (var pair in _entries)
         {
            var expired = false;

            lock (pair.Value)
            {
               expired = pair.Value.ExpiresAtUnixSeconds <= nowUnix;
            }

            if (expired)
            {
               _entries.TryRemove(pair);
            }
         }

         if (_entries.Count < _maxEntries)
         {
            return;
         }

         var targetEvictions = Math.Max(1, _maxEntries / 8);
         var evicted = 0;

         foreach (var pair in _entries)
         {
            var canEvict = false;

            lock (pair.Value)
            {
               canEvict = pair.Value.IsCompleted;
            }

            if (canEvict && _entries.TryRemove(pair))
            {
               evicted++;

               if (evicted >= targetEvictions)
               {
                  break;
               }
            }
         }
      }
      finally
      {
         Volatile.Write(ref _pruning, 0);
      }
   }
}
