using System.Globalization;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.Core.Requests;

namespace Beskar.Pipelines.Example.Core.Handlers;

public sealed class OrderEventNotificationHandler : IEventHandler<OrderPlacedEvent>
{
   public ValueTask HandleAsync(OrderPlacedEvent domainEvent, PipelineContext context, CancellationToken ct)
   {
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"    [Event:Notify] Sent confirmation for {domainEvent.OrderId} ({domainEvent.Quantity}x {domainEvent.Sku}) to {context.UserId}"));

      return ValueTask.CompletedTask;
   }
}
