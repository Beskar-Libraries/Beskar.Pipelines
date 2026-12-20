using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.AspNetCore.Requests;

namespace Beskar.Pipelines.Example.AspNetCore.Handlers;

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
            PipelineError.Unauthorized("auth.invalid_credentials", "Invalid credentials.")));
      }

      var principal = new PipelinePrincipal(
         userId: "user-42",
         displayName: "Din Djarin",
         tenantId: "guild-eu",
         roles: ["member", "admin"],
         scopes: ["orders:write"],
         expiresAtUtc: clock.GetUtcNow().AddHours(2));

      var token = authenticator.IssueToken(principal);

      // DEMO ONLY: secure: false allows plain http://127.0.0.1 loopback in --self-test.
      // In production over HTTPS, always keep secure: true and avoid returning raw session tokens in JSON bodies when using HttpOnly cookies.
      if (context.Transport.TryGetFeature<ICookieTransport>(out var cookies))
      {
         cookies.SetCookie(authOptions.CookieName, token, CookieSpec.SecureSession(TimeSpan.FromHours(2), secure: false));
      }

      return ValueTask.FromResult(PipelineResult<LoginResponse>.Ok(
         new LoginResponse(principal.UserId, principal.DisplayName, token, context.Language)));
   }
}
