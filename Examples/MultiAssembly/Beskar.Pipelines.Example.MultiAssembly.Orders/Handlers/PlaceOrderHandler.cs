using System.Globalization;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Orders.Module.Requests;
using Shared.Contracts;

namespace Orders.Module.Handlers;

internal sealed class PlaceOrderHandler(IPipelineDispatcher dispatcher)
   : ICommandHandler<PlaceOrderCommand, PipelineResult<OrderReceipt>>
{
   private static int _sequence;

   public async ValueTask<PipelineResult<OrderReceipt>> HandleAsync(
      PlaceOrderCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var orderId = string.Create(CultureInfo.InvariantCulture, $"MOD-ORD-{Interlocked.Increment(ref _sequence):D4}");
      var total = command.Quantity * command.UnitPrice;
      var receipt = new OrderReceipt(orderId, command.Sku, command.Quantity, total, context.UserId);

      await dispatcher.PublishAsync(new OrderPlacedEvent(orderId, command.Sku, total), context, ct).ConfigureAwait(false);
      return PipelineResult<OrderReceipt>.Ok(receipt);
   }
}
