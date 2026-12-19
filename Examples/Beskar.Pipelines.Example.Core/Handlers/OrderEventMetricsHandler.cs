using System.Globalization;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.Core.Requests;

namespace Beskar.Pipelines.Example.Core.Handlers;

public sealed class OrderEventMetricsHandler : IEventHandler<OrderPlacedEvent>
{
   public ValueTask HandleAsync(OrderPlacedEvent domainEvent, PipelineContext context, CancellationToken ct)
   {
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"    [Event:Metrics] Recorded order {domainEvent.OrderId} (corr={context.CorrelationId})"));

      return ValueTask.CompletedTask;
   }
}
