using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.Core.Requests;

[Authorize]
[CacheResponse(30, VaryByLanguage = true, VaryByPrincipal = true)]
public sealed record GetProfileQuery : IQuery<PipelineResult<ProfileSnapshot>>;
