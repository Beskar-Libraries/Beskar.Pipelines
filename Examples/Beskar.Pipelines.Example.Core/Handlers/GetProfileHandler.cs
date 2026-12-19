using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.Core.Requests;

namespace Beskar.Pipelines.Example.Core.Handlers;

public sealed class GetProfileHandler : IQueryHandler<GetProfileQuery, PipelineResult<ProfileSnapshot>>
{
   private static int _fetchCounter;

   public ValueTask<PipelineResult<ProfileSnapshot>> HandleAsync(
      GetProfileQuery query,
      PipelineContext context,
      CancellationToken ct)
   {
      var count = Interlocked.Increment(ref _fetchCounter);
      var snapshot = new ProfileSnapshot(
         context.UserId,
         context.Principal.DisplayName,
         context.Principal.TenantId,
         context.Language,
         count);

      return ValueTask.FromResult(PipelineResult<ProfileSnapshot>.Ok(snapshot));
   }
}
