using Beskar.Audit.Contracts.Enums;

namespace Beskar.Pipelines.Audit.Models;

internal readonly record struct AuditStageMetadata(
   string EventCode,
   string Category,
   string? ScopeTypeOverride,
   AuditSeverity SuccessSeverity,
   bool RecordFailures,
   bool RecordExceptions);
