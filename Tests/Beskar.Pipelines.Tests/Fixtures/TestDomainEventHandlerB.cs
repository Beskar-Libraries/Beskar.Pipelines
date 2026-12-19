using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestDomainEventHandlerB : IEventHandler<TestDomainEvent>
{
   public int ReceivedCount { get; private set; }

   public ValueTask HandleAsync(TestDomainEvent domainEvent, PipelineContext context, CancellationToken ct)
   {
      ReceivedCount++;
      return ValueTask.CompletedTask;
   }
}
