using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.FullStack.Requests;

[Authorize]
public sealed record GetClusterProfileQuery : IQuery<PipelineResult<string>>;
