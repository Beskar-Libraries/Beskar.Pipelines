using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Audit.Interfaces;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

[Audited("target.boom")]
public sealed record ThrowingTargetIdCommand : ICommand<PipelineResult<int>>, IAuditableRequest
{
   public string? AuditTargetId => throw new InvalidOperationException("TargetId failed.");
}
