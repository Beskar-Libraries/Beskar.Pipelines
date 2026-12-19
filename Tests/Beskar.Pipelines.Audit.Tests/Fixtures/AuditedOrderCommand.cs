using Beskar.Audit.Contracts.Primitives;
using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Audit.Interfaces;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

[Authorize]
[Audited("orders.create", Category = "Orders")]
public sealed record AuditedOrderCommand(string OrderId, decimal Amount, bool Fail = false, bool Throw = false)
   : ICommand<PipelineResult<string>>, IAuditableRequest
{
   public string? AuditTargetId => OrderId;

   public void WriteAuditFields(ref AuditExtraFieldsWriter fields)
      => fields.Add("amount", Amount);
}
