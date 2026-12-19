using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed class MixedPostOrderHandler : ICommandHandler<MixedPostOrderCommand, PipelineResult<MixedPostOrderResponse>>
{
   public ValueTask<PipelineResult<MixedPostOrderResponse>> HandleAsync(
      MixedPostOrderCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<MixedPostOrderResponse>.Ok(new MixedPostOrderResponse(
         command.Tenant,
         command.Priority,
         command.Client,
         command.Preference,
         command.Sku,
         command.Amount)));
}
