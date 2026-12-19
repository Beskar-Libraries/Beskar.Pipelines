namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Optional contract implemented by cached queries to provide a deterministic, allocation-conscious cache key segment.
/// </summary>
public interface ICacheKeyable
{
   /// <summary>Returns the deterministic cache key segment identifying this request's parameters.</summary>
   public string GetCacheKey();
}
