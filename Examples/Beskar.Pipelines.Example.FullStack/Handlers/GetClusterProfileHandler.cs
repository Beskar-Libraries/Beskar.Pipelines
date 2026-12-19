using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.FullStack.Requests;

namespace Beskar.Pipelines.Example.FullStack.Handlers;

public sealed class GetClusterProfileHandler : IQueryHandler<GetClusterProfileQuery, PipelineResult<string>>
{
   public ValueTask<PipelineResult<string>> HandleAsync(
      GetClusterProfileQuery query,
      PipelineContext context,
      CancellationToken ct)
      => ValueTask.FromResult(PipelineResult<string>.Ok($"{context.Principal.DisplayName} ({context.Principal.TenantId})"));
}
