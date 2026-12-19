using System.Globalization;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Shared.Contracts;

namespace Billing.Module.Handlers;

internal sealed class BillingOrderEventHandler(ModuleEventLog log) : IEventHandler<OrderPlacedEvent>
{
   public ValueTask HandleAsync(OrderPlacedEvent domainEvent, PipelineContext context, CancellationToken ct)
   {
      log.Entries.Enqueue(string.Create(
         CultureInfo.InvariantCulture,
         $"[Billing.Module] Queued invoice draft for {domainEvent.OrderId} ({domainEvent.Total:F2})"));

      return ValueTask.CompletedTask;
   }
}
