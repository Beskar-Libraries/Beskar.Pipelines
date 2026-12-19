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

               if (!existing.IsCompleted)
               {
                  cachedResponse = default;
                  return IdempotencyAcquireResult.InProgress;
               }

               if (existing.CachedResponse is TResponse typed)
               {
                  cachedResponse = typed;
                  return IdempotencyAcquireResult.Replayed;
               }

               if (existing.CachedResponse is null && default(TResponse) is null)
               {
                  cachedResponse = default;
                  return IdempotencyAcquireResult.Replayed;
               }

               _entries.TryRemove(new KeyValuePair<string, IdempotencyEntry>(key, existing));
               continue;
            }
         }

         var fresh = new IdempotencyEntry
         {
            IsCompleted = false,
            ExpiresAtUnixSeconds = expUnix
         };

         if (_entries.TryAdd(key, fresh))
         {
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
            IsCompleted = true,
            ExpiresAtUnixSeconds = expUnix,
            CachedResponse = response
         };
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

   private void PruneOrEvict(long nowUnix)
   {
      foreach (var pair in _entries)
      {
         if (pair.Value.ExpiresAtUnixSeconds <= nowUnix)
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
         if (pair.Value.IsCompleted && _entries.TryRemove(pair))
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
