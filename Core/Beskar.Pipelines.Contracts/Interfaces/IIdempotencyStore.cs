using System.Diagnostics.CodeAnalysis;
using Beskar.Pipelines.Contracts.Enums;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Pluggable deduplication store backing <c>[Idempotent]</c> command execution across retries.
/// </summary>
public interface IIdempotencyStore
{
   /// <summary>Attempts to claim an in-flight slot for <paramref name="key"/> or returns an already completed cached value.</summary>
   public IdempotencyAcquireResult TryAcquire<TResponse>(
      string key,
      TimeSpan ttl,
      [MaybeNull] out TResponse cachedResponse);

   /// <summary>Commits the completed <paramref name="response"/> for <paramref name="key"/> until <paramref name="ttl"/> elapses.</summary>
   public void Complete<TResponse>(string key, TResponse response, TimeSpan ttl);

   /// <summary>Releases an in-flight claim after a transient failure so the caller may safely retry.</summary>
   public void Abandon(string key);
}
