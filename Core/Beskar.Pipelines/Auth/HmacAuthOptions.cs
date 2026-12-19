namespace Beskar.Pipelines.Auth;

/// <summary>
/// Configuration options for <see cref="HmacSessionAuthenticator"/> including zero-downtime key rotation and transport extraction.
/// </summary>
public sealed class HmacAuthOptions
{
   /// <summary>Primary shared secret used to sign newly issued HMAC-SHA256 session tokens.</summary>
   public string SecretKey { get; set; } = string.Empty;

   /// <summary>Optional previous secret keys accepted during verification for zero-downtime key rotation.</summary>
   public string[] PreviousSecretKeys { get; set; } = [];

   /// <summary>Cookie name used when the active transport supports <c>ICookieTransport</c>.</summary>
   public string CookieName { get; set; } = "beskar_sid";

   /// <summary>Metadata or header name inspected for Bearer tokens.</summary>
   public string AuthorizationHeaderName { get; set; } = "Authorization";

   /// <summary>Fallback metadata key used by non-cookie transports (such as WebSockets or MQTT) to return issued tokens.</summary>
   public string FallbackTokenMetadataKey { get; set; } = "X-Session-Token";

   /// <summary>Default lifetime of newly issued tokens.</summary>
   public TimeSpan TokenLifetime { get; set; } = TimeSpan.FromHours(12);

   /// <summary>Whether verified tokens are cached in a bounded, expiry- and revocation-checked span cache for 0 B repeat authentication.</summary>
   public bool EnableVerifiedTokenCache { get; set; } = true;

   /// <summary>Maximum number of verified tokens retained in memory when <see cref="EnableVerifiedTokenCache"/> is enabled.</summary>
   public int MaxCachedTokens { get; set; } = 10_000;

   /// <summary>Whether unsafe HTTP methods authenticated via session cookies enforce <c>Sec-Fetch-Site</c> and <c>Origin</c> CSRF validation (defaults to <see langword="true"/>).</summary>
   public bool EnforceCookieCsrfProtection { get; set; } = true;

   /// <summary>When <see langword="true"/>, unsafe HTTP methods authenticated via cookies are rejected if neither <c>Sec-Fetch-Site</c> nor <c>Origin</c> is present (defaults to <see langword="false"/> to allow non-browser HTTP clients).</summary>
   public bool RequireBrowserOriginHeadersForCookieWrites { get; set; }

   /// <summary>Optional allowlist of explicit cross-origin values (for example, <c>"https://app.example.com"</c>) permitted on cookie-authenticated unsafe HTTP methods.</summary>
   public string[] AllowedCookieOrigins { get; set; } = [];
}
