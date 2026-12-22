using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.Core.Requests;
using Beskar.Pipelines.Transports;

namespace Beskar.Pipelines.Example.Core.Handlers;

public sealed class LoginHandler(ITokenAuthenticator authenticator, HmacAuthOptions authOptions, TimeProvider clock)
   : ICommandHandler<LoginCommand, PipelineResult<LoginResponse>>
{
   public ValueTask<PipelineResult<LoginResponse>> HandleAsync(
      LoginCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      if (!string.Equals(command.Username, "din", StringComparison.OrdinalIgnoreCase)
         || !string.Equals(command.Password, "beskar-pass", StringComparison.Ordinal))
      {
         return ValueTask.FromResult(PipelineResult<LoginResponse>.Fail(
            PipelineError.Unauthorized("auth.invalid_credentials", "Invalid username or password.")));
      }

      var principal = new PipelinePrincipal(
         userId: "user-42",
         displayName: "Din Djarin",
         tenantId: "guild-eu",
         roles: ["member", "admin"],
         scopes: ["orders:write", "profile:read"],
         expiresAtUtc: clock.GetUtcNow().AddHours(2));

      var token = authenticator.IssueToken(principal);

      // DEMO ONLY: production login handlers should rely on HttpOnly cookies and avoid returning raw session tokens in JSON bodies.
      context.WriteSessionToken(token, authOptions, secureCookie: true);

      return ValueTask.FromResult(PipelineResult<LoginResponse>.Ok(
         new LoginResponse(principal.UserId, principal.DisplayName, token, context.Language)));
   }
}
