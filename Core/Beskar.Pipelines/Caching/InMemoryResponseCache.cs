using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Caching;

/// <summary>
/// Thread-safe, strictly memory-bounded in-memory response cache using an injected <see cref="TimeProvider"/>.
/// </summary>
public sealed class InMemoryResponseCache : IResponseCache
{
   private readonly ConcurrentDictionary<string, ResponseCacheEntry> _entries = new(StringComparer.Ordinal);
   private readonly TimeProvider _timeProvider;
   private readonly int _maxEntries;
   private int _pruning;

   /// <summary>Initializes a new <see cref="InMemoryResponseCache"/>.</summary>
   public InMemoryResponseCache(TimeProvider? timeProvider = null, int maxEntries = 20_000)
   {
      _timeProvider = timeProvider ?? TimeProvider.System;
      _maxEntries = Math.Max(64, maxEntries);
   }

   /// <summary>Current approximate number of cached entries.</summary>
   public int Count => _entries.Count;

   /// <inheritdoc />
   public bool TryGet<TResponse>(string key, [MaybeNullWhen(false)] out TResponse value)
   {
      if (_entries.TryGetValue(key, out var entry))
      {
         var nowTicks = _timeProvider.GetUtcNow().UtcTicks;

         if (entry.ExpiresAtUtcTicks > nowTicks)
         {
            if (entry.Value is TResponse typed)
            {
               value = typed;
               return true;
            }

            if (entry.Value is null && default(TResponse) is null)
            {
               value = default!;
               return true;
            }
         }
         else
         {
            _entries.TryRemove(new KeyValuePair<string, ResponseCacheEntry>(key, entry));
         }
      }

      value = default;
      return false;
   }

   /// <inheritdoc />
   public void Set<TResponse>(string key, TResponse value, TimeSpan ttl)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(key);

      if (ttl <= TimeSpan.Zero)
      {
         _entries.TryRemove(key, out _);
         return;
      }

      var nowTicks = _timeProvider.GetUtcNow().UtcTicks;
      var ttlTicks = ttl.Ticks;
      var expTicks = nowTicks > DateTimeOffset.MaxValue.UtcTicks - ttlTicks
         ? DateTimeOffset.MaxValue.UtcTicks
         : nowTicks + ttlTicks;

      if (_entries.Count >= _maxEntries && !_entries.ContainsKey(key))
      {
         PruneOrEvict(nowTicks);
      }

      _entries[key] = new ResponseCacheEntry(expTicks, value);
   }

   private void PruneOrEvict(long nowTicks)
   {
      if (Interlocked.CompareExchange(ref _pruning, 1, 0) != 0)
      {
         return;
      }

      try
      {
         foreach (var pair in _entries)
         {
            if (pair.Value.ExpiresAtUtcTicks <= nowTicks)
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
            if (_entries.TryRemove(pair))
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
