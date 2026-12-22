using System.Collections.Concurrent;
using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Example.FullStack;

internal sealed class SignalingRevocationStore(TimeProvider timeProvider) : ITokenRevocationStore
{
   private readonly InMemoryTokenRevocationStore _inner = new(timeProvider);
   private readonly ConcurrentDictionary<string, TaskCompletionSource> _waiters = new(StringComparer.Ordinal);

   public bool IsRevoked(string tokenId)
      => _inner.IsRevoked(tokenId);

   public void Revoke(string tokenId, DateTimeOffset expiresAtUtc)
   {
      _inner.Revoke(tokenId, expiresAtUtc);

      if (_waiters.TryGetValue(tokenId, out var waiter))
      {
         waiter.TrySetResult();
      }
   }

   public Task WaitForRevokedAsync(string tokenId, TimeSpan timeout)
   {
      var waiter = _waiters.GetOrAdd(
         tokenId,
         static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

      if (_inner.IsRevoked(tokenId))
      {
         waiter.TrySetResult();
      }

      return waiter.Task.WaitAsync(timeout);
   }
}
