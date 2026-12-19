using Beskar.Audit.Contracts.Enums;

namespace Beskar.Pipelines.Audit.Attributes;

/// <summary>
/// Opts a pipeline command or query into compile-time <c>Beskar.Audit</c> compliance recording via <see cref="Stages.AuditStage{TRequest, TResponse}"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
public sealed class AuditedAttribute : Attribute
{
   private AuditSeverity _severity = AuditSeverity.Notice;

   /// <summary>Initializes an <see cref="AuditedAttribute"/> deriving the event code automatically from the request type name.</summary>
   public AuditedAttribute()
   {
   }

   /// <summary>Initializes an <see cref="AuditedAttribute"/> with an explicit audit <paramref name="eventCode"/>.</summary>
   public AuditedAttribute(string eventCode)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(eventCode);
      EventCode = eventCode;
   }

   /// <summary>Explicit audit event code (for example, <c>orders.created</c>). When omitted, derived from the request type name.</summary>
   public string? EventCode { get; }

   /// <summary>Optional audit category override (defaults to <see cref="Options.PipelineAuditOptions.DefaultCategory"/>).</summary>
   public string? Category { get; set; }

   /// <summary>Optional audit scope type override (defaults to tenant or pipeline scope).</summary>
   public string? ScopeType { get; set; }

   /// <summary>Optional audit severity override for successful executions.</summary>
   public AuditSeverity Severity
   {
      get => _severity;
      set
      {
         _severity = value;
         HasCustomSeverity = true;
      }
   }

   /// <summary>Whether domain/pipeline error results are recorded (defaults to <see langword="true"/>).</summary>
   public bool RecordFailures { get; set; } = true;

   /// <summary>Whether unhandled handler exceptions are recorded before rethrowing (defaults to <see langword="true"/>).</summary>
   public bool RecordExceptions { get; set; } = true;

   internal bool HasCustomSeverity { get; private set; }
}
