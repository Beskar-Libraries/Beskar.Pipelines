using System.Collections.Concurrent;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Concurrency;

/// <summary>
/// Lock-free atomic bulkhead concurrency limiter backed by compare-and-swap slot counters.
/// </summary>
public sealed class InMemoryConcurrencyLimiter : IConcurrencyLimiter
{
   private readonly ConcurrentDictionary<string, ConcurrencySlotCounter> _counters = new(StringComparer.Ordinal);
   private readonly int _maxBuckets;
   private int _pruning;

   /// <summary>Initializes a new <see cref="InMemoryConcurrencyLimiter"/> with the default idle-bucket prune threshold.</summary>
   public InMemoryConcurrencyLimiter()
      : this(4_096)
   {
   }

   /// <summary>Initializes a new <see cref="InMemoryConcurrencyLimiter"/> with an explicit idle-bucket prune threshold.</summary>
   public InMemoryConcurrencyLimiter(int maxBuckets)
   {
      _maxBuckets = Math.Max(64, maxBuckets);
   }

   /// <summary>Current approximate number of tracked concurrency buckets.</summary>
   public int TrackedBuckets => _counters.Count;

   /// <inheritdoc />
   public bool TryEnter(string bucket, int maxConcurrent)
   {
      ArgumentException.ThrowIfNullOrEmpty(bucket);

      var clampedMax = Math.Max(1, maxConcurrent);

      if (_counters.Count >= _maxBuckets && !_counters.ContainsKey(bucket))
      {
         TryPruneIdleBuckets();
      }

      while (true)
      {
         var counter = _counters.GetOrAdd(bucket, static _ => new ConcurrencySlotCounter());

         if (counter.TryEnter(clampedMax, out var wasRemoved))
         {
            return true;
         }

         if (!wasRemoved)
         {
            return false;
         }

         _counters.TryRemove(new KeyValuePair<string, ConcurrencySlotCounter>(bucket, counter));
      }
   }

   /// <inheritdoc />
   public void Exit(string bucket)
   {
      if (!string.IsNullOrEmpty(bucket) && _counters.TryGetValue(bucket, out var counter))
      {
         counter.Exit();
      }
   }

   private void TryPruneIdleBuckets()
   {
      if (Interlocked.CompareExchange(ref _pruning, 1, 0) != 0)
      {
         return;
      }

      try
      {
         foreach (var pair in _counters)
         {
            if (pair.Value.TryMarkRemovedIfIdle())
            {
               _counters.TryRemove(pair);
            }
         }
      }
      finally
      {
         Volatile.Write(ref _pruning, 0);
      }
   }
}
