using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[Authorize]
[CacheResponse(60, VaryByLanguage = true, VaryByPrincipal = true)]
public sealed record TestCachedQuery(int Id) : IQuery<PipelineResult<string>>;
