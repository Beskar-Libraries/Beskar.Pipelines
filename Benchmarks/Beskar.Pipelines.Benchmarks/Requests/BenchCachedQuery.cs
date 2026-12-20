using System.Globalization;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Benchmarks.Requests;

[CacheResponse(3600, VaryByLanguage = true, VaryByPrincipal = false)]
public readonly record struct BenchCachedQuery(int Id) : IQuery<PipelineResult<int>>, ICacheKeyable
{
   public string GetCacheKey()
      => Id.ToString(CultureInfo.InvariantCulture);
}
