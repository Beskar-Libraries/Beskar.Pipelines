using System.Collections.Concurrent;
using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Mqtt.Tests.Fixtures;

public sealed class SignalingTokenRevocationStore(TimeProvider timeProvider) : ITokenRevocationStore
{
   private readonly InMemoryTokenRevocationStore _inner = new(timeProvider);
   private readonly ConcurrentDictionary<string, TaskCompletionSource> _waiters = new(StringComparer.Ordinal);

   public bool IsRevoked(string tokenId)
      => _inner.IsRevoked(tokenId);

   public void Revoke(string tokenId, DateTimeOffset expiresAtUtc)
   {
      _inner.Revoke(tokenId, expiresAtUtc);

      if (_waiters.TryRemove(tokenId, out var waiter))
      {
         waiter.TrySetResult();
      }
   }

   public Task WaitForRevokedAsync(string tokenId, TimeSpan timeout)
   {
      if (_inner.IsRevoked(tokenId))
      {
         return Task.CompletedTask;
      }

      var waiter = _waiters.GetOrAdd(
         tokenId,
         static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

      if (_inner.IsRevoked(tokenId))
      {
         waiter.TrySetResult();
         _waiters.TryRemove(tokenId, out _);
         return Task.CompletedTask;
      }

      return waiter.Task.WaitAsync(timeout);
   }
}
