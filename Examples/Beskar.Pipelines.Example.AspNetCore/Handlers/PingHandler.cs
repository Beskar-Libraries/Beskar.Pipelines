using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.AspNetCore.Requests;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Example.AspNetCore.Handlers;

[PipelineHandler(ServiceLifetime.Singleton)]
public sealed class PingHandler : IQueryHandler<PingQuery, PipelineResult<PingResponse>>
{
   public ValueTask<PipelineResult<PingResponse>> HandleAsync(
      PingQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<PingResponse>.Ok(new PingResponse("ok")));
}
