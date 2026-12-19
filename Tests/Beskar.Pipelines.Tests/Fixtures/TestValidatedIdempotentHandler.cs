using System.Globalization;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestValidatedIdempotentHandler : ICommandHandler<TestValidatedIdempotentCommand, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      TestValidatedIdempotentCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok(
         string.Create(CultureInfo.InvariantCulture, $"{command.Sku}:{command.Quantity}")));
}
