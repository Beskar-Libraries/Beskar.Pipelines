using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed class BindAllParamsHandler : IQueryHandler<BindAllParamsQuery, PipelineResult<BindAllParamsResponse>>
{
   public ValueTask<PipelineResult<BindAllParamsResponse>> HandleAsync(
      BindAllParamsQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<BindAllParamsResponse>.Ok(
         new BindAllParamsResponse(query.Id, query.Count, query.Priority, query.Tenant, query.Theme)));
}
