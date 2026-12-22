using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.Core.Requests;
using Beskar.Pipelines.Transports;

namespace Beskar.Pipelines.Example.Core.Handlers;

public sealed class LogoutHandler(ITokenRevocationStore revocations, HmacAuthOptions authOptions)
   : ICommandHandler<LogoutCommand, PipelineResult<PipelineUnit>>
{
   public ValueTask<PipelineResult<PipelineUnit>> HandleAsync(
      LogoutCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      context.ClearSessionToken(authOptions, revocations, secureCookie: true);

      return ValueTask.FromResult(PipelineUnit.Ok);
   }
}
