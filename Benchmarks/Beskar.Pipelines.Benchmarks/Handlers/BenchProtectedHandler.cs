using Beskar.Pipelines.Benchmarks.Requests;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Benchmarks.Handlers;

[PipelineHandler(ServiceLifetime.Singleton)]
public sealed class BenchProtectedHandler : ICommandHandler<BenchProtectedCommand, PipelineResult<int>>
{
   public ValueTask<PipelineResult<int>> HandleAsync(
      BenchProtectedCommand command,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<int>.Ok(command.Value + 1));
}
