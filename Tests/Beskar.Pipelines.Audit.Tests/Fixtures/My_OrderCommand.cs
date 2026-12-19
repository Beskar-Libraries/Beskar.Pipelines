using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

[Audited]
public sealed record My_OrderCommand : ICommand<PipelineResult<int>>;
