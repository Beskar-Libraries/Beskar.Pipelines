using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public sealed class My_OrderHandler : ICommandHandler<My_OrderCommand, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      My_OrderCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Ok(1));
}
