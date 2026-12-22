using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Tests.Fixtures;

internal sealed class MinimalIdempotencyStore : IIdempotencyStore
{
   public IdempotencyAcquireResult TryAcquire<TResponse>(string key, TimeSpan ttl, out TResponse? cachedResponse)
   {
      cachedResponse = default;
      return IdempotencyAcquireResult.Acquired;
   }

   public void Complete<TResponse>(string key, TResponse response, TimeSpan ttl)
   {
   }

   public void Abandon(string key)
   {
   }
}
