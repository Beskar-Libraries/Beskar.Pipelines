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
   private static readonly SearchValues<char> ForbiddenNameChars = SearchValues.Create("\r\n\0;= \t");
   private static readonly SearchValues<char> ForbiddenValueChars = SearchValues.Create("\r\n\0;");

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
            value = new string(pair[(eq + 1)..].Trim());
            return true;
         }
      }

      return false;
   }

   /// <summary>Formats an RFC 6265 <c>Set-Cookie</c> header value from <paramref name="spec"/>, failing closed against CRLF and delimiter injection.</summary>
   public static string FormatSetCookie(string name, string value, in CookieSpec spec)
   {
      ValidateCookieName(name);
      ValidateHeaderValue(value, nameof(value));

      var path = string.IsNullOrEmpty(spec.Path) ? "/" : spec.Path;
      ValidateHeaderValue(path, nameof(spec));

      if (!string.IsNullOrEmpty(spec.Domain))
      {
         ValidateHeaderValue(spec.Domain, nameof(spec));
      }

      ValidateCookieSecurityConstraints(name, path, spec.Domain, spec.Secure, spec.SameSite, nameof(spec));

      var sb = new StringBuilder(64 + name.Length + value.Length);
      sb.Append(name).Append('=').Append(value);

      if (spec.MaxAge.HasValue)
      {
         var seconds = Math.Max(0L, (long)spec.MaxAge.Value.TotalSeconds);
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
      ValidateHeaderValue(effectivePath, nameof(path));

      if (!string.IsNullOrEmpty(domain))
      {
         ValidateHeaderValue(domain, nameof(domain));
      }

      var isHostPrefix = name.StartsWith("__Host-", StringComparison.Ordinal);
      var isSecurePrefix = name.StartsWith("__Secure-", StringComparison.Ordinal);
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

   internal static void ValidateCookieSecurityConstraints(
      string name,
      string effectivePath,
      string? domain,
      bool secure,
      CookieSameSite sameSite,
      string paramName)
   {
      if (sameSite == CookieSameSite.None && !secure)
      {
         throw new ArgumentException("Cookies with SameSite=None must also specify Secure=true.", paramName);
      }

      if (name.StartsWith("__Secure-", StringComparison.Ordinal) && !secure)
      {
         throw new ArgumentException("Cookies with the __Secure- prefix require Secure=true.", paramName);
      }

      if (name.StartsWith("__Host-", StringComparison.Ordinal)
         && (!secure || !string.IsNullOrEmpty(domain) || !string.Equals(effectivePath, "/", StringComparison.Ordinal)))
      {
         throw new ArgumentException("Cookies with the __Host- prefix require Secure=true, Path='/', and no Domain attribute.", paramName);
      }
   }

   private static void ValidateCookieName(string name)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(name);

      if (name.AsSpan().IndexOfAny(ForbiddenNameChars) >= 0)
      {
         throw new ArgumentException("Cookie name contains invalid RFC 6265 or control characters.", nameof(name));
      }
   }

   private static void ValidateHeaderValue(string value, string paramName)
   {
      ArgumentNullException.ThrowIfNull(value, paramName);

      if (value.AsSpan().IndexOfAny(ForbiddenValueChars) >= 0)
      {
         throw new ArgumentException("Cookie attribute or value contains forbidden control or delimiter characters.", paramName);
      }
   }
}
