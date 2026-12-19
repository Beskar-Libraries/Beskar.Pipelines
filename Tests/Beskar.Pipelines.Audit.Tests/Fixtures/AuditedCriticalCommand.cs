using Beskar.Audit.Contracts.Enums;
using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

[Audited("security.purge", Severity = AuditSeverity.Critical)]
public sealed record AuditedCriticalCommand : ICommand<PipelineResult<PipelineUnit>>;
