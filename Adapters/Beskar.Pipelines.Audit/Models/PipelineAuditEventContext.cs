using Beskar.Audit.Contracts.Enums;
using Beskar.Pipelines.Audit.Enums;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Models;

/// <summary>
/// Execution snapshot supplied to <see cref="Options.PipelineAuditOptions.MessageFormatter"/> and <see cref="Options.PipelineAuditOptions.OnAuditError"/>.
/// </summary>
public sealed record PipelineAuditEventContext(
   string EventCode,
   string RequestName,
   string Category,
   string ScopeType,
   string ScopeId,
   string ActorId,
   string TargetId,
   AuditSeverity Severity,
   PipelineAuditOutcome Outcome,
   double DurationMilliseconds,
   string CorrelationId,
   PipelineError? Error,
   Exception? Exception,
   PipelineContext PipelineContext);
