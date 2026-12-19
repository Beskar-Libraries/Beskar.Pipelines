using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Billing.Module.Requests;

[Authorize(Roles = ["member", "admin"])]
public sealed record ChargeInvoiceCommand(string OrderId, decimal Amount)
   : ICommand<PipelineResult<InvoiceReceipt>>;
