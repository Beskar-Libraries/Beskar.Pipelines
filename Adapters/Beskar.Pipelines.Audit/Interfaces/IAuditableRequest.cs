using Beskar.Audit.Contracts.Primitives;

namespace Beskar.Pipelines.Audit.Interfaces;

/// <summary>
/// Optional zero-reflection contract allowing audited requests to provide a domain target identifier and structured audit fields.
/// </summary>
public interface IAuditableRequest
{
   /// <summary>Optional target resource identifier (for example, order ID or account ID) written as the audit record <c>TargetId</c>.</summary>
   public string? AuditTargetId { get; }

   /// <summary>Optional callback writing request-specific structured extra fields into <paramref name="fields"/>.</summary>
   public void WriteAuditFields(ref AuditExtraFieldsWriter fields)
   {
   }
}
