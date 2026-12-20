using System.Globalization;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[CacheResponse(60, VaryByLanguage = false, VaryByPrincipal = false)]
public sealed class TestCacheKeyableQuery(int id, string ignoredNoise)
   : IQuery<PipelineResult<int>>, ICacheKeyable
{
   public int Id { get; } = id;

   public string IgnoredNoise { get; } = ignoredNoise;

   public string GetCacheKey()
      => string.Create(CultureInfo.InvariantCulture, $"ck:{Id}");
}
