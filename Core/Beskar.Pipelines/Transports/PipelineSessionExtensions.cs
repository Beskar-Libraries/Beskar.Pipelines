using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Transports;

/// <summary>
/// Transport-agnostic session helpers writing cookies when supported or falling back to response metadata on non-cookie transports.
/// </summary>
public static class PipelineSessionExtensions
{
   extension(PipelineContext context)
   {
      /// <summary>Delivers an issued session token via <see cref="ICookieTransport"/> when available, otherwise via fallback response metadata.</summary>
      public void WriteSessionToken(string token, HmacAuthOptions options, bool secureCookie = true)
      {
         ArgumentNullException.ThrowIfNull(context);
         ArgumentException.ThrowIfNullOrWhiteSpace(token);
         ArgumentNullException.ThrowIfNull(options);

         if (!string.IsNullOrEmpty(options.CookieName)
            && context.Transport.TryGetFeature<ICookieTransport>(out var cookies))
         {
            cookies.SetCookie(options.CookieName, token, CookieSpec.SecureSession(options.TokenLifetime, secure: secureCookie));
         }
         else if (!string.IsNullOrEmpty(options.FallbackTokenMetadataKey))
         {
            context.Transport.SetResponseMetadata(options.FallbackTokenMetadataKey, token);
         }
      }

      /// <summary>Clears the active session token cookie or metadata, resets <see cref="PipelineContext.Principal"/> to anonymous, and optionally revokes the current token server-side.</summary>
      public void ClearSessionToken(
         HmacAuthOptions options,
         ITokenRevocationStore? revocationStore = null,
         bool secureCookie = true)
      {
         ArgumentNullException.ThrowIfNull(context);
         ArgumentNullException.ThrowIfNull(options);

         if (revocationStore is not null
            && context.IsAuthenticated
            && !string.IsNullOrEmpty(context.Principal.TokenId))
         {
            revocationStore.Revoke(context.Principal.TokenId, context.Principal.ExpiresAtUtc);
         }

         context.Principal = PipelinePrincipal.Anonymous;

         if (!string.IsNullOrEmpty(options.CookieName)
            && context.Transport.TryGetFeature<ICookieTransport>(out var cookies))
         {
            cookies.DeleteCookie(options.CookieName, CookieSpec.SecureSession(TimeSpan.Zero, secure: secureCookie));
         }
         else if (!string.IsNullOrEmpty(options.FallbackTokenMetadataKey))
         {
            context.Transport.SetResponseMetadata(options.FallbackTokenMetadataKey, string.Empty);
         }
      }
   }
}
