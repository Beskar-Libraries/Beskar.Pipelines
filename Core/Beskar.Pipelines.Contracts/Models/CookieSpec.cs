using Beskar.Pipelines.Contracts.Enums;

namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Transport-agnostic cookie specification consumed by adapters implementing <c>ICookieTransport</c>.
/// </summary>
public readonly record struct CookieSpec(
   TimeSpan? MaxAge = null,
   string Path = "/",
   string? Domain = null,
   bool HttpOnly = true,
   bool Secure = true,
   CookieSameSite SameSite = CookieSameSite.Lax)
{
   /// <summary>Creates a hardened <c>HttpOnly</c> session cookie configuration.</summary>
   public static CookieSpec SecureSession(TimeSpan maxAge, bool secure = true)
      => new(MaxAge: maxAge, Path: "/", Domain: null, HttpOnly: true, Secure: secure, SameSite: CookieSameSite.Lax);

   /// <summary>Creates a client-readable preference cookie configuration (for example, language selection).</summary>
   public static CookieSpec Preference(TimeSpan maxAge, bool secure = false)
      => new(MaxAge: maxAge, Path: "/", Domain: null, HttpOnly: false, Secure: secure, SameSite: CookieSameSite.Lax);
}
