namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Enables automatic transport-agnostic response caching for a read-only query.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class CacheResponseAttribute(int ttlSeconds) : Attribute
{
   /// <summary>Cache entry lifetime in seconds.</summary>
   public int TtlSeconds { get; } = ttlSeconds;

   /// <summary>Whether cache keys vary by resolved caller language.</summary>
   public bool VaryByLanguage { get; init; } = true;

   /// <summary>Whether cache keys vary by authenticated principal partition key. Defaults to <see langword="true"/> automatically when combined with <see cref="AuthorizeAttribute"/> unless explicitly set to <see langword="false"/>.</summary>
   public bool VaryByPrincipal { get; init; }
}
