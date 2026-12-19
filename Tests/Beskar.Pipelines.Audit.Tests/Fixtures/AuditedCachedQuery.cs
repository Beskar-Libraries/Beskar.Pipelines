using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

[CacheResponse(60)]
[Audited("cached.read")]
public sealed record AuditedCachedQuery(int Key) : IQuery<PipelineResult<int>>;
