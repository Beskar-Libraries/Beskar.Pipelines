using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Transports;

/// <summary>
/// Framework-agnostic RFC 6265 <c>Cookie</c> header span parser and CRLF-safe <c>Set-Cookie</c> header formatter for raw HTTP transports.
/// </summary>
public static class RawHttpCookieFormatter
{
   internal static readonly SearchValues<char> AllowedNameChars =
      SearchValues.Create("!#$%&'*+-.^_`|~0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

   /// <summary>Parses a raw HTTP <c>Cookie</c> header using span slicing and extracts <paramref name="name"/>.</summary>
   public static bool TryFindCookie(
      ReadOnlySpan<char> cookieHeader,
      ReadOnlySpan<char> name,
      [NotNullWhen(true)] out string? value)
   {
      value = null;

      if (cookieHeader.IsEmpty || name.IsEmpty)
      {
         return false;
      }

      while (!cookieHeader.IsEmpty)
      {
         var semi = cookieHeader.IndexOf(';');
         ReadOnlySpan<char> pair;

         if (semi >= 0)
         {
            pair = cookieHeader[..semi];
            cookieHeader = cookieHeader[(semi + 1)..];
         }
         else
         {
            pair = cookieHeader;
            cookieHeader = default;
         }

         pair = pair.Trim();

         if (pair.IsEmpty)
         {
            continue;
         }

         var eq = pair.IndexOf('=');

         if (eq <= 0)
         {
            continue;
         }

         var keySpan = pair[..eq].Trim();

         if (keySpan.Equals(name, StringComparison.Ordinal))
         {
            var valSpan = pair[(eq + 1)..].Trim();

            if (valSpan.Length >= 2 && valSpan[0] == '"' && valSpan[^1] == '"')
            {
               valSpan = valSpan[1..^1];
            }

            value = new string(valSpan);
            return true;
         }
      }

      return false;
   }

   /// <summary>Formats an RFC 6265 <c>Set-Cookie</c> header value from <paramref name="spec"/>, failing closed against CRLF and delimiter injection.</summary>
   public static string FormatSetCookie(string name, string value, in CookieSpec spec)
   {
      ValidateCookieName(name);
      ValidateCookieValue(value, nameof(value));

      var path = string.IsNullOrEmpty(spec.Path) ? "/" : spec.Path;
      ValidateCookiePath(path, nameof(spec));

      if (!string.IsNullOrEmpty(spec.Domain))
      {
         ValidateCookieDomain(spec.Domain, nameof(spec));
      }

      ValidateCookieSecurityConstraints(name, path, spec.Domain, spec.Secure, spec.SameSite, nameof(spec));

      var sb = new StringBuilder(64 + name.Length + value.Length);
      sb.Append(name).Append('=').Append(value);

      if (spec.MaxAge.HasValue)
      {
         var maxAge = spec.MaxAge.Value;
         var seconds = maxAge <= TimeSpan.Zero
            ? 0L
            : Math.Max(1L, (long)Math.Ceiling(maxAge.TotalSeconds));
         sb.Append("; Max-Age=").Append(seconds.ToString(CultureInfo.InvariantCulture));
      }

      sb.Append("; Path=").Append(path);

      if (!string.IsNullOrEmpty(spec.Domain))
      {
         sb.Append("; Domain=").Append(spec.Domain);
      }

      if (spec.Secure)
      {
         sb.Append("; Secure");
      }

      if (spec.HttpOnly)
      {
         sb.Append("; HttpOnly");
      }

      switch (spec.SameSite)
      {
         case CookieSameSite.None:
            sb.Append("; SameSite=None");
            break;

         case CookieSameSite.Lax:
            sb.Append("; SameSite=Lax");
            break;

         case CookieSameSite.Strict:
            sb.Append("; SameSite=Strict");
            break;
      }

      return sb.ToString();
   }

   /// <summary>Formats an RFC 6265 deletion <c>Set-Cookie</c> header value expiring immediately.</summary>
   public static string FormatDeleteCookie(
      string name,
      string path = "/",
      string? domain = null,
      bool secure = false,
      bool httpOnly = false,
      CookieSameSite sameSite = CookieSameSite.Unspecified)
   {
      ValidateCookieName(name);
      var effectivePath = string.IsNullOrEmpty(path) ? "/" : path;
      ValidateCookiePath(effectivePath, nameof(path));

      if (!string.IsNullOrEmpty(domain))
      {
         ValidateCookieDomain(domain, nameof(domain));
      }

      var isHostPrefix = name.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase);
      var isSecurePrefix = name.StartsWith("__Secure-", StringComparison.OrdinalIgnoreCase);
      var effectiveSecure = secure || isHostPrefix || isSecurePrefix;

      if (isHostPrefix)
      {
         if (!string.IsNullOrEmpty(domain) || !string.Equals(effectivePath, "/", StringComparison.Ordinal))
         {
            throw new ArgumentException("Cookies with the __Host- prefix require Path='/' and no Domain attribute.", nameof(name));
         }
      }

      if (sameSite == CookieSameSite.None && !effectiveSecure)
      {
         throw new ArgumentException("Cookies with SameSite=None must also specify Secure=true.", nameof(sameSite));
      }

      var sb = new StringBuilder(96 + name.Length);
      sb.Append(name).Append("=; Max-Age=0; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Path=")
         .Append(effectivePath);

      if (!string.IsNullOrEmpty(domain))
      {
         sb.Append("; Domain=").Append(domain);
      }

      if (effectiveSecure)
      {
         sb.Append("; Secure");
      }

      if (httpOnly)
      {
         sb.Append("; HttpOnly");
      }

      switch (sameSite)
      {
         case CookieSameSite.None:
            sb.Append("; SameSite=None");
            break;

         case CookieSameSite.Lax:
            sb.Append("; SameSite=Lax");
            break;

         case CookieSameSite.Strict:
            sb.Append("; SameSite=Strict");
            break;
      }

      return sb.ToString();
   }

   /// <summary>Formats an RFC 6265 deletion <c>Set-Cookie</c> header value preserving security attributes from <paramref name="spec"/>.</summary>
   public static string FormatDeleteCookie(string name, in CookieSpec spec)
      => FormatDeleteCookie(
         name,
         string.IsNullOrEmpty(spec.Path) ? "/" : spec.Path,
         spec.Domain,
         spec.Secure,
         spec.HttpOnly,
         spec.SameSite);

   /// <summary>Validates cookie prefix and SameSite security invariants.</summary>
   public static void ValidateCookieSecurityConstraints(
      string name,
      string effectivePath,
      string? domain,
      bool secure,
      CookieSameSite sameSite,
      string paramName)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(name, paramName);

      if (sameSite == CookieSameSite.None && !secure)
      {
         throw new ArgumentException("Cookies with SameSite=None must also specify Secure=true.", paramName);
      }

      if (name.StartsWith("__Secure-", StringComparison.OrdinalIgnoreCase) && !secure)
      {
         throw new ArgumentException("Cookies with the __Secure- prefix require Secure=true.", paramName);
      }

      if (name.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase)
         && (!secure || !string.IsNullOrEmpty(domain) || !string.Equals(effectivePath, "/", StringComparison.Ordinal)))
      {
         throw new ArgumentException("Cookies with the __Host- prefix require Secure=true, Path='/', and no Domain attribute.", paramName);
      }
   }

   /// <summary>Validates that <paramref name="name"/> is a non-empty RFC 6265 / RFC 9110 token.</summary>
   public static void ValidateCookieName(string name, string paramName = "name")
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(name, paramName);

      if (name.AsSpan().ContainsAnyExcept(AllowedNameChars))
      {
         throw new ArgumentException("Cookie name contains invalid RFC 6265 token characters.", paramName);
      }
   }

   /// <summary>Validates that <paramref name="name"/> is a valid RFC 9110 HTTP header token.</summary>
   public static void ValidateHeaderName(string name, string paramName = "name")
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(name, paramName);

      if (name.AsSpan().ContainsAnyExcept(AllowedNameChars))
      {
         throw new ArgumentException("HTTP header name contains invalid RFC 9110 token characters.", paramName);
      }
   }

   /// <summary>Validates that <paramref name="value"/> contains no forbidden HTTP header control or non-ASCII characters.</summary>
   public static void ValidateHeaderValue(string value, string paramName = "value")
   {
      ArgumentNullException.ThrowIfNull(value, paramName);

      var span = value.AsSpan();

      for (var i = 0; i < span.Length; i++)
      {
         var ch = span[i];

         if (ch != '\t' && ch is < '\x20' or > '\x7E')
         {
            throw new ArgumentException("HTTP header value contains forbidden control or non-ASCII characters.", paramName);
         }
      }
   }

   private static void ValidateCookieValue(string value, string paramName)
   {
      ArgumentNullException.ThrowIfNull(value, paramName);

      var span = value.AsSpan();

      for (var i = 0; i < span.Length; i++)
      {
         var ch = span[i];

         if (ch is < '\x21' or > '\x7E' or '"' or ',' or ';' or '\\')
         {
            throw new ArgumentException("Cookie value contains forbidden RFC 6265 control, delimiter, or non-ASCII characters.", paramName);
         }
      }
   }

   /// <summary>Validates that <paramref name="path"/> contains no control, semicolon, or non-ASCII characters.</summary>
   public static void ValidateCookiePath(string path, string paramName = "path")
   {
      ArgumentNullException.ThrowIfNull(path, paramName);

      var span = path.AsSpan();

      for (var i = 0; i < span.Length; i++)
      {
         var ch = span[i];

         if (ch is < '\x21' or > '\x7E' or ';')
         {
            throw new ArgumentException("Cookie Path contains forbidden control, delimiter, or non-ASCII characters.", paramName);
         }
      }
   }

   /// <summary>Validates that <paramref name="domain"/> contains only valid hostname characters.</summary>
   public static void ValidateCookieDomain(string domain, string paramName = "domain")
   {
      ArgumentNullException.ThrowIfNull(domain, paramName);

      var span = domain.AsSpan();

      for (var i = 0; i < span.Length; i++)
      {
         var ch = span[i];
         var valid = ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-';

         if (!valid)
         {
            throw new ArgumentException("Cookie Domain contains invalid hostname or control characters.", paramName);
         }
      }
   }
}
