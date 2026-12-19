using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.AspNetCore.Requests;

namespace Beskar.Pipelines.Example.AspNetCore.Handlers;

public sealed class LogoutHandler(ITokenRevocationStore revocations, HmacAuthOptions authOptions)
   : ICommandHandler<LogoutCommand, PipelineResult<PipelineUnit>>
{
   public ValueTask<PipelineResult<PipelineUnit>> HandleAsync(
      LogoutCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      revocations.Revoke(context.Principal.TokenId, context.Principal.ExpiresAtUtc);

      if (context.Transport.TryGetFeature<ICookieTransport>(out var cookies))
      {
         cookies.DeleteCookie(authOptions.CookieName);
      }

      return ValueTask.FromResult(PipelineUnit.Ok);
   }
}
