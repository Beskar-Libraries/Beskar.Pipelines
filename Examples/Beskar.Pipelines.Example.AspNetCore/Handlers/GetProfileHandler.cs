using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.AspNetCore.Requests;

namespace Beskar.Pipelines.Example.AspNetCore.Handlers;

public sealed class GetProfileHandler : IQueryHandler<GetProfileQuery, PipelineResult<ProfileResponse>>
{
   public ValueTask<PipelineResult<ProfileResponse>> HandleAsync(
      GetProfileQuery query,
      PipelineContext context,
      CancellationToken ct)
   {
      var roles = query.IncludeRoles ? context.Principal.Roles.ToArray() : [];

      var response = new ProfileResponse(
         context.UserId,
         context.Principal.DisplayName,
         context.Language,
         query.ClientApp,
         roles);

      return ValueTask.FromResult(PipelineResult<ProfileResponse>.Ok(response));
   }
}
