using System.Collections.Concurrent;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Auth;

/// <summary>
/// Thread-safe, bounded in-memory revocation store tracking invalidated token identifiers until expiration.
/// </summary>
public sealed class InMemoryTokenRevocationStore : ITokenRevocationStore
{
   private readonly ConcurrentDictionary<string, long> _revoked = new(StringComparer.Ordinal);
   private readonly TimeProvider _timeProvider;
   private readonly int _pruneThreshold;
   private int _opsSincePrune;
   private int _hasEntries;

   /// <summary>Initializes a new <see cref="InMemoryTokenRevocationStore"/>.</summary>
   public InMemoryTokenRevocationStore(TimeProvider? timeProvider = null, int pruneThreshold = 1024)
   {
      _timeProvider = timeProvider ?? TimeProvider.System;
      _pruneThreshold = Math.Max(64, pruneThreshold);
   }

   /// <inheritdoc />
   public void Revoke(string tokenId, DateTimeOffset expiresAtUtc)
   {
      if (string.IsNullOrWhiteSpace(tokenId))
      {
         return;
      }

      var expUnix = expiresAtUtc.ToUnixTimeSeconds();
      var nowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();

      if (expUnix <= nowUnix)
      {
         return;
      }

      _revoked[tokenId] = expUnix;
      Volatile.Write(ref _hasEntries, 1);

      if (Interlocked.Increment(ref _opsSincePrune) >= _pruneThreshold)
      {
         Interlocked.Exchange(ref _opsSincePrune, 0);
         PruneExpired(nowUnix);
      }
   }

   /// <inheritdoc />
   public bool IsRevoked(string tokenId)
   {
      if (string.IsNullOrEmpty(tokenId) || Volatile.Read(ref _hasEntries) == 0)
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

   private void PruneExpired(long nowUnix)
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
