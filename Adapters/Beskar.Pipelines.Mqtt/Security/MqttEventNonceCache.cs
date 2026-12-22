using System.Collections.Concurrent;

namespace Beskar.Pipelines.Mqtt.Security;

internal sealed class MqttEventNonceCache
{
   private readonly ConcurrentDictionary<string, long> _entries = new(StringComparer.Ordinal);
   private readonly Lock _pruneLock = new();
   private readonly int _maxEntries;
   private readonly TimeProvider _timeProvider;

   public MqttEventNonceCache(int maxEntries, TimeProvider timeProvider)
   {
      ArgumentNullException.ThrowIfNull(timeProvider);

      _maxEntries = Math.Max(16, maxEntries);
      _timeProvider = timeProvider;
   }

   public bool TryTrack(string nonceKey, long expiresAtUnix)
   {
      var nowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();

      if (_entries.TryGetValue(nonceKey, out var existingExp))
      {
         if (existingExp > nowUnix)
         {
            return false;
         }

         return _entries.TryUpdate(nonceKey, expiresAtUnix, existingExp);
      }

      if (_entries.Count >= _maxEntries)
      {
         lock (_pruneLock)
         {
            if (_entries.TryGetValue(nonceKey, out existingExp))
            {
               return existingExp <= nowUnix && _entries.TryUpdate(nonceKey, expiresAtUnix, existingExp);
            }

            if (_entries.Count >= _maxEntries)
            {
               PruneExpiredUnderLock(nowUnix);

               if (_entries.Count >= _maxEntries)
               {
                  return false;
               }
            }

            return _entries.TryAdd(nonceKey, expiresAtUnix);
         }
      }

      if (_entries.TryAdd(nonceKey, expiresAtUnix))
      {
         return true;
      }

      if (_entries.TryGetValue(nonceKey, out existingExp) && existingExp <= nowUnix)
      {
         return _entries.TryUpdate(nonceKey, expiresAtUnix, existingExp);
      }

      return false;
   }

   public void Remove(string nonceKey, long expectedExpiresAtUnix)
      => _entries.TryRemove(new KeyValuePair<string, long>(nonceKey, expectedExpiresAtUnix));

   public void Clear()
      => _entries.Clear();

   private void PruneExpiredUnderLock(long nowUnix)
   {
      foreach (var pair in _entries)
      {
         if (pair.Value <= nowUnix)
         {
            _entries.TryRemove(pair);
         }
      }
   }
}
