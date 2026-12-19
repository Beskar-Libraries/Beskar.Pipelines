using System.Globalization;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Shared.Contracts;

namespace Orders.Module.Handlers;

internal sealed class OrdersEventRecorder(ModuleEventLog log) : IEventHandler<OrderPlacedEvent>
{
   public ValueTask HandleAsync(OrderPlacedEvent domainEvent, PipelineContext context, CancellationToken ct)
   {
      log.Entries.Enqueue(string.Create(
         CultureInfo.InvariantCulture,
         $"[Orders.Module] Recorded fulfillment for {domainEvent.OrderId} ({domainEvent.Sku}, {domainEvent.Total:F2})"));

      return ValueTask.CompletedTask;
   }
}
