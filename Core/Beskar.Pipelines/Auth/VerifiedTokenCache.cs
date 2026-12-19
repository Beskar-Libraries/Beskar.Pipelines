using System.Diagnostics.CodeAnalysis;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Auth;

internal sealed class VerifiedTokenCache
{
   private const int ShardCount = 16;
   private const int ShardMask = ShardCount - 1;

   private readonly Dictionary<string, PipelinePrincipal>[] _shards;
   private readonly Lock[] _locks;
   private readonly int _maxPerShard;

   public VerifiedTokenCache(int maxEntries = 10_000)
   {
      _maxPerShard = Math.Max(16, maxEntries / ShardCount);
      _shards = new Dictionary<string, PipelinePrincipal>[ShardCount];
      _locks = new Lock[ShardCount];

      for (var i = 0; i < ShardCount; i++)
      {
         _shards[i] = new Dictionary<string, PipelinePrincipal>(StringComparer.Ordinal);
         _locks[i] = new Lock();
      }
   }

   public bool TryGet(ReadOnlySpan<char> token, [NotNullWhen(true)] out PipelinePrincipal? principal)
   {
      var shardIndex = string.GetHashCode(token, StringComparison.Ordinal) & ShardMask;
      var shard = _shards[shardIndex];

      lock (_locks[shardIndex])
      {
         var lookup = shard.GetAlternateLookup<ReadOnlySpan<char>>();
         return lookup.TryGetValue(token, out principal);
      }
   }

   public void Set(ReadOnlySpan<char> token, PipelinePrincipal principal, DateTimeOffset nowUtc)
   {
      var shardIndex = string.GetHashCode(token, StringComparison.Ordinal) & ShardMask;
      var shard = _shards[shardIndex];

      lock (_locks[shardIndex])
      {
         var lookup = shard.GetAlternateLookup<ReadOnlySpan<char>>();

         if (lookup.ContainsKey(token))
         {
            lookup[token] = principal;
            return;
         }

         if (shard.Count >= _maxPerShard)
         {
            PruneOrEvict(shard, nowUtc, _maxPerShard);
         }

         shard[new string(token)] = principal;
      }
   }

   public void Remove(ReadOnlySpan<char> token)
   {
      var shardIndex = string.GetHashCode(token, StringComparison.Ordinal) & ShardMask;
      var shard = _shards[shardIndex];

      lock (_locks[shardIndex])
      {
         var lookup = shard.GetAlternateLookup<ReadOnlySpan<char>>();
         lookup.Remove(token);
      }
   }

   public void Clear()
   {
      for (var i = 0; i < ShardCount; i++)
      {
         lock (_locks[i])
         {
            _shards[i].Clear();
         }
      }
   }

   private static void PruneOrEvict(Dictionary<string, PipelinePrincipal> shard, DateTimeOffset nowUtc, int maxPerShard)
   {
      List<string>? expired = null;

      foreach (var pair in shard)
      {
         if (pair.Value.ExpiresAtUtc <= nowUtc)
         {
            expired ??= [];
            expired.Add(pair.Key);
         }
      }

      if (expired is not null)
      {
         for (var i = 0; i < expired.Count; i++)
         {
            shard.Remove(expired[i]);
         }

         if (shard.Count < maxPerShard)
         {
            return;
         }
      }

      var targetEvictions = Math.Max(1, maxPerShard / 4);
      var toRemove = new List<string>(targetEvictions);

      foreach (var pair in shard)
      {
         toRemove.Add(pair.Key);

         if (toRemove.Count >= targetEvictions)
         {
            break;
         }
      }

      for (var i = 0; i < toRemove.Count; i++)
      {
         shard.Remove(toRemove[i]);
      }
   }
}
