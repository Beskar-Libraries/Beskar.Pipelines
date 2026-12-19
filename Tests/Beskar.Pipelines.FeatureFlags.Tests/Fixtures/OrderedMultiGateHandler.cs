using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.FeatureFlags.Tests.Fixtures;

public sealed class OrderedMultiGateHandler : ICommandHandler<OrderedMultiGateCommand, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      OrderedMultiGateCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Ok(1));
}
