namespace Beskar.Pipelines.Localization;

/// <summary>
/// Configuration options governing language negotiation across cookies, metadata or headers, and fallback defaults.
/// </summary>
public sealed class LanguageOptions
{
   /// <summary>Supported language codes ordered by preference (for example, <c>["en", "de", "es"]</c>).</summary>
   public string[] SupportedLanguages { get; set; } = ["en", "de", "es"];

   /// <summary>Default fallback language when no supported preference is supplied.</summary>
   public string DefaultLanguage { get; set; } = "en";

   /// <summary>Cookie name checked via <c>ICookieTransport</c> when supported by the active transport.</summary>
   public string CookieName { get; set; } = "beskar_lang";

   /// <summary>Metadata or header name checked for explicit single-request language overrides (for example, <c>"X-Lang"</c>).</summary>
   public string OverrideMetadataKey { get; set; } = "X-Lang";

   /// <summary>Metadata or header name checked for RFC 9110 <c>Accept-Language</c> negotiation.</summary>
   public string AcceptLanguageHeaderName { get; set; } = "Accept-Language";

   /// <summary>Response metadata or header name populated with the resolved language.</summary>
   public string ResponseHeaderName { get; set; } = "Content-Language";
}
