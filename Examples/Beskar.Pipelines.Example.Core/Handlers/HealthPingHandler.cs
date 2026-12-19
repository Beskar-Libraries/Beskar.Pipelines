using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.Core.Requests;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Example.Core.Handlers;

[PipelineHandler(ServiceLifetime.Singleton)]
public sealed class HealthPingHandler : IQueryHandler<HealthPingQuery, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      HealthPingQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok("pong"));
}
