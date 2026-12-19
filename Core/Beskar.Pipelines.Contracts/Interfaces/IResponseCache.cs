using System.Diagnostics.CodeAnalysis;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Pluggable transport-agnostic response cache backing <c>[CacheResponse]</c> queries.
/// </summary>
public interface IResponseCache
{
   /// <summary>Attempts to retrieve an unexpired cached response for <paramref name="key"/>.</summary>
   public bool TryGet<TResponse>(string key, [MaybeNullWhen(false)] out TResponse value);

   /// <summary>Stores <paramref name="value"/> under <paramref name="key"/> for <paramref name="ttl"/>.</summary>
   public void Set<TResponse>(string key, TResponse value, TimeSpan ttl);
}
