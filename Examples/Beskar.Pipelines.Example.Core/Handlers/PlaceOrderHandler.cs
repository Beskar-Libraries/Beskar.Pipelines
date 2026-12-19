using System.Globalization;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.Core.Requests;

namespace Beskar.Pipelines.Example.Core.Handlers;

public sealed class PlaceOrderHandler(IPipelineDispatcher dispatcher)
   : ICommandHandler<PlaceOrderCommand, PipelineResult<OrderReceipt>>
{
   private static int _counter;

   public async ValueTask<PipelineResult<OrderReceipt>> HandleAsync(
      PlaceOrderCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var id = string.Create(CultureInfo.InvariantCulture, $"ORD-{Interlocked.Increment(ref _counter):D4}");
      var receipt = new OrderReceipt(id, command.Sku, command.Quantity, context.UserId, context.Language);

      await dispatcher.PublishParallelAsync(new OrderPlacedEvent(id, command.Sku, command.Quantity), context, ct).ConfigureAwait(false);
      return PipelineResult<OrderReceipt>.Ok(receipt);
   }
}
