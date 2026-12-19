using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestDomainEventHandlerA : IEventHandler<TestDomainEvent>
{
   public int ReceivedSum { get; private set; }

   public ValueTask HandleAsync(TestDomainEvent domainEvent, PipelineContext context, CancellationToken ct)
   {
      ReceivedSum += domainEvent.Id;
      return ValueTask.CompletedTask;
   }
}
