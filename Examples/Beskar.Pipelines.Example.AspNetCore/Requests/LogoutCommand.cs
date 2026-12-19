using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.AspNetCore.Requests;

[Authorize]
[HttpEndpoint("POST", "/api/auth/logout")]
public sealed record LogoutCommand : ICommand<PipelineResult<PipelineUnit>>;
