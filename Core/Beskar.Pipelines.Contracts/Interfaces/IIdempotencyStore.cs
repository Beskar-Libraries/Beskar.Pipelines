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

   /// <summary>
   /// Attempts to claim an in-flight slot for <paramref name="key"/> bound to an optional <paramref name="requestFingerprint"/>,
   /// returning an opaque <paramref name="leaseToken"/> that prevents stale executions from overwriting or releasing a newer claim.
   /// </summary>
   public IdempotencyAcquireResult TryAcquire<TResponse>(
      string key,
      TimeSpan ttl,
      string? requestFingerprint,
      out long leaseToken,
      [MaybeNull] out TResponse cachedResponse)
   {
      if (requestFingerprint is not null)
      {
         throw new NotSupportedException(
            $"IIdempotencyStore implementation '{GetType().Name}' must override TryAcquire(..., requestFingerprint, out leaseToken, out cachedResponse) to enforce payload fingerprinting.");
      }

      leaseToken = 0;
      return TryAcquire(key, ttl, out cachedResponse);
   }

   /// <summary>Commits the completed <paramref name="response"/> for <paramref name="key"/> until <paramref name="ttl"/> elapses.</summary>
   public void Complete<TResponse>(string key, TResponse response, TimeSpan ttl);

   /// <summary>Commits the completed <paramref name="response"/> only if <paramref name="leaseToken"/> still owns the active claim for <paramref name="key"/>.</summary>
   public void Complete<TResponse>(string key, long leaseToken, TResponse response, TimeSpan ttl)
      => Complete(key, response, ttl);

   /// <summary>Releases an in-flight claim after a transient failure so the caller may safely retry.</summary>
   public void Abandon(string key);

   /// <summary>Releases an in-flight claim only if <paramref name="leaseToken"/> still owns the active claim for <paramref name="key"/>.</summary>
   public void Abandon(string key, long leaseToken)
      => Abandon(key);
}
