using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Stages;

namespace Beskar.Pipelines.Tests.Fixtures;

[SkipPipelineStage(typeof(CorrelationStage<,>))]
public sealed record TestSkippedStageQuery : IQuery<PipelineResult<string>>;
