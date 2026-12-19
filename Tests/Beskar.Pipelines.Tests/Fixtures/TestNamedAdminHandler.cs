using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestNamedAdminHandler : ICommandHandler<TestNamedAdminCommand, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      TestNamedAdminCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var stamped = context.TryGetItem<string>("admin-stage", out var tag) ? tag : "none";
      return ValueTask.FromResult(PipelineResult<string>.Ok(stamped));
   }
}
