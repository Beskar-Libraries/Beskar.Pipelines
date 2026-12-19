using Beskar.Pipelines.Contracts.Enums;

namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Transport-agnostic cookie specification consumed by adapters implementing <c>ICookieTransport</c>.
/// Zero-initialized <see langword="default"/> values safely resolve to <c>Path = "/"</c>, <c>HttpOnly = true</c>,
/// <c>Secure = true</c>, and <c>SameSite = CookieSameSite.Lax</c>.
/// </summary>
public readonly record struct CookieSpec
{
   private readonly string? _path;
   private readonly bool _notHttpOnly;
   private readonly bool _notSecure;
   private readonly byte _sameSiteStored;

   /// <summary>Initializes a new <see cref="CookieSpec"/> with hardened defaults.</summary>
   public CookieSpec(
      TimeSpan? MaxAge = null,
      string Path = "/",
      string? Domain = null,
      bool HttpOnly = true,
      bool Secure = true,
      CookieSameSite SameSite = CookieSameSite.Lax)
   {
      this.MaxAge = MaxAge;
      this.Path = Path;
      this.Domain = Domain;
      this.HttpOnly = HttpOnly;
      this.Secure = Secure;
      this.SameSite = SameSite;
   }

   /// <summary>Optional relative cookie expiration duration.</summary>
   public TimeSpan? MaxAge { get; init; }

   /// <summary>Cookie path scope (defaults to <c>"/"</c>).</summary>
   public string Path
   {
      get => string.IsNullOrEmpty(_path) ? "/" : _path;
      init => _path = string.IsNullOrEmpty(value) || string.Equals(value, "/", StringComparison.Ordinal) ? null : value;
   }

   /// <summary>Optional cookie domain scope.</summary>
   public string? Domain { get; init; }

   /// <summary>Whether client-side scripts are blocked from reading the cookie (defaults to <see langword="true"/>).</summary>
   public bool HttpOnly
   {
      get => !_notHttpOnly;
      init => _notHttpOnly = !value;
   }

   /// <summary>Whether the cookie is restricted to HTTPS connections (defaults to <see langword="true"/>).</summary>
   public bool Secure
   {
      get => !_notSecure;
      init => _notSecure = !value;
   }

   /// <summary>Cross-site request cookie transmission policy (defaults to <see cref="CookieSameSite.Lax"/>).</summary>
   public CookieSameSite SameSite
   {
      get => DecodeSameSite(_sameSiteStored);
      init => _sameSiteStored = EncodeSameSite(value);
   }

   /// <summary>Creates a hardened <c>HttpOnly</c> session cookie configuration.</summary>
   public static CookieSpec SecureSession(TimeSpan maxAge, bool secure = true)
      => new(MaxAge: maxAge, Path: "/", Domain: null, HttpOnly: true, Secure: secure, SameSite: CookieSameSite.Lax);

   /// <summary>Creates a client-readable preference cookie configuration (for example, language selection).</summary>
   public static CookieSpec Preference(TimeSpan maxAge, bool secure = false)
      => new(MaxAge: maxAge, Path: "/", Domain: null, HttpOnly: false, Secure: secure, SameSite: CookieSameSite.Lax);

   private static byte EncodeSameSite(CookieSameSite sameSite)
      => sameSite switch
      {
         CookieSameSite.Lax => 0,
         CookieSameSite.Unspecified => 1,
         CookieSameSite.None => 2,
         CookieSameSite.Strict => 3,
         _ => 1
      };

   private static CookieSameSite DecodeSameSite(byte stored)
      => stored switch
      {
         0 => CookieSameSite.Lax,
         1 => CookieSameSite.Unspecified,
         2 => CookieSameSite.None,
         3 => CookieSameSite.Strict,
         _ => CookieSameSite.Unspecified
      };
}
