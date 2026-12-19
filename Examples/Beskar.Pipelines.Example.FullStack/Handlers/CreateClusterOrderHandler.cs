using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.FullStack.Requests;

namespace Beskar.Pipelines.Example.FullStack.Handlers;

public sealed class CreateClusterOrderHandler(IPipelineDispatcher dispatcher)
   : ICommandHandler<CreateClusterOrderCommand, PipelineResult<ClusterOrderReceipt>>
{
   public async ValueTask<PipelineResult<ClusterOrderReceipt>> HandleAsync(
      CreateClusterOrderCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var receipt = new ClusterOrderReceipt(command.OrderRef, command.Sku, command.Amount, context.UserId);

      await dispatcher.PublishAsync(
         new ClusterOrderCreatedEvent(command.OrderRef, command.Sku, command.Amount),
         context,
         ct).ConfigureAwait(false);

      return PipelineResult<ClusterOrderReceipt>.Ok(receipt);
   }
}
