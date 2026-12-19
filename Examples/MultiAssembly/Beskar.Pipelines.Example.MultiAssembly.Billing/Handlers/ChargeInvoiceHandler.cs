using System.Globalization;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Billing.Module.Requests;

namespace Billing.Module.Handlers;

internal sealed class ChargeInvoiceHandler : ICommandHandler<ChargeInvoiceCommand, PipelineResult<InvoiceReceipt>>
{
   private static int _sequence;

   public ValueTask<PipelineResult<InvoiceReceipt>> HandleAsync(
      ChargeInvoiceCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var invoiceId = string.Create(CultureInfo.InvariantCulture, $"INV-{Interlocked.Increment(ref _sequence):D4}");
      var receipt = new InvoiceReceipt(invoiceId, command.OrderId, command.Amount, context.UserId);
      return ValueTask.FromResult(PipelineResult<InvoiceReceipt>.Ok(receipt));
   }
}
