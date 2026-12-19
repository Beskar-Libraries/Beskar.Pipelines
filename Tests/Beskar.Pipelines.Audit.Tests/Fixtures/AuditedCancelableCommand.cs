using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

[Audited("cancel.op")]
public sealed record AuditedCancelableCommand(bool ThrowCanceled) : ICommand<PipelineResult<int>>;
