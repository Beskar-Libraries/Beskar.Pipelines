using System.Globalization;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.AspNetCore.Requests;

namespace Beskar.Pipelines.Example.AspNetCore.Handlers;

public sealed class CreateOrderHandler : ICommandHandler<CreateOrderCommand, PipelineResult<OrderCreatedResponse>>
{
   private static int _counter;

   public ValueTask<PipelineResult<OrderCreatedResponse>> HandleAsync(
      CreateOrderCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var id = string.Create(CultureInfo.InvariantCulture, $"HTTP-ORD-{Interlocked.Increment(ref _counter):D4}");
      var response = new OrderCreatedResponse(id, command.Sku, command.Quantity, context.UserId);
      return ValueTask.FromResult(PipelineResult<OrderCreatedResponse>.Ok(response));
   }
}
