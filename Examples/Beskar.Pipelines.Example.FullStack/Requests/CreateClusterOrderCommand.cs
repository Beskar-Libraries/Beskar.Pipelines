using Beskar.Audit.Contracts.Primitives;
using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Audit.Interfaces;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;

namespace Beskar.Pipelines.Example.FullStack.Requests;

[Authorize(Roles = ["member", "admin"])]
[FeatureGate("checkout.v2")]
[Audited("orders.create", Category = "Orders")]
public sealed record CreateClusterOrderCommand(string OrderRef, string Sku, decimal Amount)
   : ICommand<PipelineResult<ClusterOrderReceipt>>, IValidatable, IAuditableRequest
{
   public string? AuditTargetId => OrderRef;

   public bool TryValidate(IPipelineLocalizer localizer, string language, out PipelineError error)
   {
      if (string.IsNullOrWhiteSpace(OrderRef) || Amount <= 0m)
      {
         error = PipelineError.Validation("validation.failed", localizer.GetString(language, "validation.failed"));
         return false;
      }

      error = default;
      return true;
   }

   public void WriteAuditFields(ref AuditExtraFieldsWriter fields)
   {
      fields.Add("sku", Sku);
      fields.Add("amount", Amount);
   }
}
