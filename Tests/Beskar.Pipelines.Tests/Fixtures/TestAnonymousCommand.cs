using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[Authorize]
[AllowAnonymous]
public sealed record TestAnonymousCommand(string Input) : ICommand<PipelineResult<string>>;
