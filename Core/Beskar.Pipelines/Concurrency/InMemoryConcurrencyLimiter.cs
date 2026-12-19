using System.Collections.Concurrent;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Concurrency;

/// <summary>
/// Lock-free atomic bulkhead concurrency limiter backed by compare-and-swap slot counters.
/// </summary>
public sealed class InMemoryConcurrencyLimiter : IConcurrencyLimiter
{
   private readonly ConcurrentDictionary<string, ConcurrencySlotCounter> _counters = new(StringComparer.Ordinal);

   /// <inheritdoc />
   public bool TryEnter(string bucket, int maxConcurrent)
   {
      var counter = _counters.GetOrAdd(bucket, static _ => new ConcurrencySlotCounter());
      return counter.TryEnter(Math.Max(1, maxConcurrent));
   }

   /// <inheritdoc />
   public void Exit(string bucket)
   {
      if (_counters.TryGetValue(bucket, out var counter))
      {
         counter.Exit();
      }
   }
}
