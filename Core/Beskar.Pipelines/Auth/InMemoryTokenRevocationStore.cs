using System.Collections.Concurrent;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Auth;

/// <summary>
/// Thread-safe, strictly memory-bounded in-memory revocation store tracking invalidated token identifiers until expiration.
/// </summary>
public sealed class InMemoryTokenRevocationStore : ITokenRevocationStore
{
   private static readonly long MaxDateTimeOffsetUnixSeconds = DateTimeOffset.MaxValue.ToUnixTimeSeconds();

   private readonly ConcurrentDictionary<string, long> _revoked = new(StringComparer.Ordinal);
   private readonly Lock _pruneLock = new();
   private readonly TimeProvider _timeProvider;

   private readonly int _pruneThreshold;
   private readonly int _maxEntries;
   private readonly bool _failClosedOnActiveEviction;

   private int _opsSincePrune;
   private int _pruning;
   private int _hasEntries;
   private long _evictedActiveCount;
   private long _activeEvictionWatermarkUnix;

   /// <summary>Initializes a new <see cref="InMemoryTokenRevocationStore"/>.</summary>
   public InMemoryTokenRevocationStore(
      TimeProvider? timeProvider = null,
      int pruneThreshold = 1024,
      int maxEntries = 100_000,
      bool failClosedOnActiveEviction = true)
   {
      _timeProvider = timeProvider ?? TimeProvider.System;
      _pruneThreshold = Math.Max(64, pruneThreshold);
      _maxEntries = Math.Max(64, maxEntries);
      _failClosedOnActiveEviction = failClosedOnActiveEviction;
   }

   /// <summary>Current approximate number of tracked revoked token identifiers.</summary>
   public int Count => _revoked.Count;

   /// <summary>Configured maximum number of active revoked token identifiers retained in memory.</summary>
   public int MaxEntries => _maxEntries;

   /// <summary>Total active, non-expired revocations evicted due to reaching <see cref="MaxEntries"/>.</summary>
   public long EvictedActiveCount => Volatile.Read(ref _evictedActiveCount);

   /// <summary>Whether <see cref="IsRevoked"/> fails closed until any actively evicted revocation expires.</summary>
   public bool FailClosedOnActiveEviction => _failClosedOnActiveEviction;

   /// <summary>UTC timestamp until which active-eviction fail-closed protection remains engaged, or <see langword="null"/> when inactive.</summary>
   public DateTimeOffset? ActiveEvictionWatermarkUtc
   {
      get
      {
         var watermark = Volatile.Read(ref _activeEvictionWatermarkUnix);
         return watermark > 0 ? DateTimeOffset.FromUnixTimeSeconds(watermark) : null;
      }
   }

   /// <inheritdoc />
   public void Revoke(string tokenId, DateTimeOffset expiresAtUtc)
   {
      if (string.IsNullOrWhiteSpace(tokenId))
      {
         return;
      }

      var now = _timeProvider.GetUtcNow();

      if (expiresAtUtc <= now)
      {
         return;
      }

      var nowUnix = now.ToUnixTimeSeconds();
      var expUnix = ComputeExpiryUnixSeconds(expiresAtUtc);

      if (expUnix <= nowUnix)
      {
         return;
      }

      if (_revoked.Count >= _maxEntries && !_revoked.ContainsKey(tokenId))
      {
         PruneOrEvict(nowUnix);
      }

      _revoked.AddOrUpdate(
         tokenId,
         static (_, newExp) => newExp,
         static (_, existing, newExp) => existing >= newExp ? existing : newExp,
         expUnix);

      Volatile.Write(ref _hasEntries, 1);

      if (Interlocked.Increment(ref _opsSincePrune) >= _pruneThreshold)
      {
         Interlocked.Exchange(ref _opsSincePrune, 0);
         TryPruneExpired(nowUnix);
      }
   }

   /// <inheritdoc />
   public bool IsRevoked(string tokenId)
   {
      if (string.IsNullOrEmpty(tokenId))
      {
         return false;
      }

      if (_failClosedOnActiveEviction)
      {
         var watermark = Volatile.Read(ref _activeEvictionWatermarkUnix);

         if (watermark > 0)
         {
            var nowUnixForWatermark = _timeProvider.GetUtcNow().ToUnixTimeSeconds();

            if (nowUnixForWatermark < watermark)
            {
               return true;
            }

            Interlocked.CompareExchange(ref _activeEvictionWatermarkUnix, 0, watermark);
         }
      }

      if (Volatile.Read(ref _hasEntries) == 0)
      {
         return false;
      }

      if (!_revoked.TryGetValue(tokenId, out var expUnix))
      {
         return false;
      }

      var nowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();

      if (expUnix <= nowUnix)
      {
         _revoked.TryRemove(new KeyValuePair<string, long>(tokenId, expUnix));
         return false;
      }

      return true;
   }

   private static long ComputeExpiryUnixSeconds(DateTimeOffset expiresAtUtc)
   {
      var expUnix = expiresAtUtc.ToUnixTimeSeconds();

      if (expUnix < MaxDateTimeOffsetUnixSeconds && DateTimeOffset.FromUnixTimeSeconds(expUnix) < expiresAtUtc)
      {
         expUnix++;
      }

      return expUnix;
   }

   private void TryPruneExpired(long nowUnix)
   {
      if (Interlocked.CompareExchange(ref _pruning, 1, 0) != 0)
      {
         return;
      }

      try
      {
         PruneExpiredCore(nowUnix);
      }
      finally
      {
         Volatile.Write(ref _pruning, 0);
      }
   }

   private void PruneOrEvict(long nowUnix)
   {
      lock (_pruneLock)
      {
         if (_revoked.Count < _maxEntries)
         {
            return;
         }

         PruneExpiredCore(nowUnix);

         if (_revoked.Count < _maxEntries)
         {
            return;
         }

         var targetEvictions = Math.Max(1, _maxEntries / 8);
         var snapshot = new List<KeyValuePair<string, long>>(_revoked.Count);

         foreach (var pair in _revoked)
         {
            snapshot.Add(pair);
         }

         snapshot.Sort(static (a, b) => a.Value.CompareTo(b.Value));

         var evicted = 0;

         for (var i = 0; i < snapshot.Count && evicted < targetEvictions; i++)
         {
            if (_revoked.TryRemove(snapshot[i]))
            {
               evicted++;

               if (snapshot[i].Value > nowUnix)
               {
                  Interlocked.Increment(ref _evictedActiveCount);
                  AdvanceWatermark(snapshot[i].Value);
               }
            }
         }
      }
   }

   private void AdvanceWatermark(long evictedExpiresAtUnix)
   {
      while (true)
      {
         var current = Volatile.Read(ref _activeEvictionWatermarkUnix);

         if (evictedExpiresAtUnix <= current)
         {
            return;
         }

         if (Interlocked.CompareExchange(ref _activeEvictionWatermarkUnix, evictedExpiresAtUnix, current) == current)
         {
            return;
         }
      }
   }

   private void PruneExpiredCore(long nowUnix)
   {
      foreach (var pair in _revoked)
      {
         if (pair.Value <= nowUnix)
         {
            _revoked.TryRemove(pair);
         }
      }
   }
}
