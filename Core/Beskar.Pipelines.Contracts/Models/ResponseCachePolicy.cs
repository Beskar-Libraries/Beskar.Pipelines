namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Immutable compile-time response cache policy attached to queries decorated with <c>[CacheResponse]</c>.
/// </summary>
public sealed class ResponseCachePolicy(string scopePrefix, int ttlSeconds, bool varyByLanguage, bool varyByPrincipal)
{
   /// <summary>Prefix isolating cache entries per query type.</summary>
   public string ScopePrefix { get; } = scopePrefix;

   /// <summary>Entry lifetime in seconds (clamped to at least 1).</summary>
   public int TtlSeconds { get; } = Math.Max(1, ttlSeconds);

   /// <summary>Whether cache keys include the resolved language.</summary>
   public bool VaryByLanguage { get; } = varyByLanguage;

   /// <summary>Whether cache keys include the authenticated principal partition key.</summary>
   public bool VaryByPrincipal { get; } = varyByPrincipal;
}
