using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

[HttpEndpoint("POST", "/forms/files", BodyMode = HttpBodyMode.Form)]
public sealed record UploadMultipartOnlyCommand : ICommand<PipelineResult<long>>;
