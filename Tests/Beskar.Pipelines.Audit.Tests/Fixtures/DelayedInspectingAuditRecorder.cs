using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.Contracts.Models;
using Beskar.Audit.Contracts.Primitives;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

internal sealed class DelayedInspectingAuditRecorder(IAuditRecorder inner, TaskCompletionSource writeStarted, TaskCompletionSource allowComplete) : IAuditRecorder
{
   public CancellationToken ObservedToken { get; private set; }
   public bool WasCanceledDuringWrite { get; private set; }

   public ValueTask<AuditRecord> RecordAsync<TEvent>(
      in TEvent auditEvent,
      AuditExtraFieldsAction? extraFields = null,
      AuditSeverity? severityOverride = null,
      CancellationToken ct = default)
      where TEvent : IAuditEvent<TEvent>
      => inner.RecordAsync(in auditEvent, extraFields, severityOverride, ct);

   public ValueTask<AuditRecord?> RecordDiffAsync<TDiff>(
      string? scopeType,
      string? scopeId,
      string? actorId,
      string? targetId,
      in TDiff before,
      in TDiff after,
      AuditExtraFieldsAction? extraFields = null,
      string? message = null,
      bool recordWhenUnchanged = false,
      string? subjectId = null,
      CancellationToken ct = default)
      where TDiff : IAuditDiffable<TDiff>
      => inner.RecordDiffAsync(scopeType, scopeId, actorId, targetId, in before, in after, extraFields, message, recordWhenUnchanged, subjectId, ct);

   public async ValueTask<AuditRecord> RecordRawAsync(
      string eventCode,
      string? scopeType = null,
      string? scopeId = null,
      string? actorId = null,
      string? targetId = null,
      AuditExtraFieldsAction? fields = null,
      string? message = null,
      AuditSeverity severity = AuditSeverity.Info,
      string? category = null,
      CancellationToken ct = default)
   {
      ObservedToken = ct;
      writeStarted.TrySetResult();
      await allowComplete.Task.ConfigureAwait(false);
      WasCanceledDuringWrite = ct.IsCancellationRequested;
      return await inner.RecordRawAsync(eventCode, scopeType, scopeId, actorId, targetId, fields, message, severity, category, ct).ConfigureAwait(false);
   }

   public IAuditOperationScope BeginOperation(
      string operationName,
      string? scopeType = null,
      string? scopeId = null,
      string? actorId = null,
      string? targetId = null,
      string? category = null,
      AuditSeverity severity = AuditSeverity.Info)
      => inner.BeginOperation(operationName, scopeType, scopeId, actorId, targetId, category, severity);
}
