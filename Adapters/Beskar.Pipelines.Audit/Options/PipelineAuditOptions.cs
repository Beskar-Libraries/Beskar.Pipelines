using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Interfaces;
using Beskar.Pipelines.Audit.Models;

namespace Beskar.Pipelines.Audit.Options;

/// <summary>
/// Configuration options controlling how <see cref="Stages.AuditStage{TRequest, TResponse}"/> records audited pipeline executions to <c>Beskar.Audit</c>.
/// </summary>
public sealed class PipelineAuditOptions
{
   /// <summary>Default audit category when not overridden on <see cref="Attributes.AuditedAttribute"/> (defaults to <c>Pipelines</c>).</summary>
   public string DefaultCategory { get; set; } = "Pipelines";

   /// <summary>Audit scope type used when the authenticated principal has a <c>TenantId</c> (defaults to <c>tenant</c>).</summary>
   public string TenantScopeType { get; set; } = "tenant";

   /// <summary>Fallback audit scope type when no <c>TenantId</c> is present (defaults to <c>pipeline</c>).</summary>
   public string FallbackScopeType { get; set; } = "pipeline";

   /// <summary>Fallback audit scope identifier when no <c>TenantId</c> is present (defaults to <c>global</c>).</summary>
   public string DefaultScopeId { get; set; } = "global";

   /// <summary>Actor identifier recorded for anonymous callers (defaults to <c>anonymous</c>).</summary>
   public string AnonymousActorId { get; set; } = "anonymous";

   /// <summary>Default severity for successful audited executions (defaults to <see cref="AuditSeverity.Notice"/>).</summary>
   public AuditSeverity DefaultSeverity { get; set; } = AuditSeverity.Notice;

   /// <summary>Severity for audited executions returning a failed pipeline result (defaults to <see cref="AuditSeverity.Warning"/>).</summary>
   public AuditSeverity FailureSeverity { get; set; } = AuditSeverity.Warning;

   /// <summary>Severity for audited requests denied by authorization with <c>Unauthorized</c> or <c>Forbidden</c> (defaults to <see cref="AuditSeverity.Warning"/>).</summary>
   public AuditSeverity AuthorizationFailureSeverity { get; set; } = AuditSeverity.Warning;

   /// <summary>Severity for audited executions throwing an unhandled exception (defaults to <see cref="AuditSeverity.Critical"/>).</summary>
   public AuditSeverity UnhandledExceptionSeverity { get; set; } = AuditSeverity.Critical;

   /// <summary>Optional severity override when an audited execution is canceled via caller <see cref="CancellationToken"/>; defaults to <see cref="UnhandledExceptionSeverity"/> when unset.</summary>
   public AuditSeverity? CancellationSeverity { get; set; }

   /// <summary>Maximum time allowed for flushing a compliance audit record after the request <see cref="CancellationToken"/> has already been canceled (defaults to 5 seconds).</summary>
   public TimeSpan PostCancellationWriteTimeout { get; set; } = TimeSpan.FromSeconds(5);

   /// <summary>Whether authorization denials (<c>401</c>/<c>403</c>) on <c>[Audited]</c> requests are recorded by <see cref="Stages.AuditAuthorizationStage{TRequest, TResponse}"/> (defaults to <see langword="true"/>).</summary>
   public bool RecordAuthorizationFailures { get; set; } = true;

   /// <summary>Whether to resolve <see cref="IAuditRecorder"/> from <c>PipelineContext.RequestServices</c> when available so scoped audit sinks share the active request transaction (defaults to <see langword="true"/>).</summary>
   public bool UseAmbientRequestServices { get; set; } = true;

   /// <summary>Whether to include the authenticated principal's <c>TokenId</c> in structured extra fields.</summary>
   public bool IncludeTokenId { get; set; } = true;

   /// <summary>Whether to include the transport <c>RemoteAddress</c> in structured extra fields.</summary>
   public bool IncludeRemoteAddress { get; set; } = true;

   /// <summary>When <see langword="true"/> (default), audit sink failures propagate to prevent silent compliance loss; when <see langword="false"/>, errors are forwarded to <see cref="OnAuditError"/>.</summary>
   public bool FailClosed { get; set; } = true;

   /// <summary>Optional delegate producing a custom human-readable audit message. Returning <see langword="null"/> falls back to the built-in default message.</summary>
   public Func<PipelineAuditEventContext, string?>? MessageFormatter { get; set; }

   /// <summary>Optional callback notified when audit recording throws while <see cref="FailClosed"/> is <see langword="false"/>.</summary>
   public Action<PipelineAuditEventContext, Exception>? OnAuditError { get; set; }

   internal IAuditRecorder? DirectRecorder { get; set; }
}
