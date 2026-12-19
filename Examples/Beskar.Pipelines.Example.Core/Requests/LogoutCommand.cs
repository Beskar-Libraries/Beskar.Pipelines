using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.Core.Requests;

[Authorize]
public sealed record LogoutCommand : ICommand<PipelineResult<PipelineUnit>>;
