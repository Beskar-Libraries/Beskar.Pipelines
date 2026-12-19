using System.Globalization;

namespace Beskar.Pipelines.Localization;

/// <summary>
/// Zero-allocation RFC 9110 <c>Accept-Language</c> negotiator matching weighted language tags against supported languages.
/// </summary>
public static class AcceptLanguageParser
{
   /// <summary>Resolves the highest-weighted supported language from <paramref name="headerValue"/>, or <see langword="null"/> when none match.</summary>
   public static string? Negotiate(ReadOnlySpan<char> headerValue, ReadOnlySpan<string> supportedLanguages)
   {
      if (headerValue.IsEmpty || supportedLanguages.IsEmpty)
      {
         return null;
      }

      if (headerValue.IndexOfAny(',', ';') < 0)
      {
         return MatchSupported(headerValue, supportedLanguages);
      }

      string? bestMatch = null;
      var bestQuality = -1.0;

      while (!headerValue.IsEmpty)
      {
         var comma = headerValue.IndexOf(',');
         ReadOnlySpan<char> item;

         if (comma >= 0)
         {
            item = headerValue[..comma];
            headerValue = headerValue[(comma + 1)..];
         }
         else
         {
            item = headerValue;
            headerValue = default;
         }

         item = item.Trim();

         if (item.IsEmpty)
         {
            continue;
         }

         var quality = 1.0;
         var tag = item;
         var semi = item.IndexOf(';');

         if (semi >= 0)
         {
            tag = item[..semi].Trim();
            var param = item[(semi + 1)..].Trim();

            if (!TryParseQuality(param, out quality))
            {
               continue;
            }
         }

         if (quality <= 0.0 || quality <= bestQuality)
         {
            continue;
         }

         var matched = MatchSupported(tag, supportedLanguages);

         if (matched is not null)
         {
            bestMatch = matched;
            bestQuality = quality;
         }
      }

      return bestMatch;
   }

   /// <summary>Matches a single language tag (exact or primary subtag, such as <c>"de-DE"</c> → <c>"de"</c>) against <paramref name="supportedLanguages"/>.</summary>
   public static string? MatchSupported(ReadOnlySpan<char> tag, ReadOnlySpan<string> supportedLanguages)
   {
      tag = tag.Trim();

      if (tag.IsEmpty || tag.Equals("*", StringComparison.Ordinal))
      {
         return null;
      }

      for (var i = 0; i < supportedLanguages.Length; i++)
      {
         if (tag.Equals(supportedLanguages[i].AsSpan(), StringComparison.OrdinalIgnoreCase))
         {
            return supportedLanguages[i];
         }
      }

      var dash = tag.IndexOf('-');

      if (dash > 0)
      {
         var primary = tag[..dash];

         for (var i = 0; i < supportedLanguages.Length; i++)
         {
            if (primary.Equals(supportedLanguages[i].AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
               return supportedLanguages[i];
            }
         }
      }

      return null;
   }

   private static bool TryParseQuality(ReadOnlySpan<char> param, out double quality)
   {
      quality = 1.0;

      while (!param.IsEmpty)
      {
         var semi = param.IndexOf(';');
         ReadOnlySpan<char> token;

         if (semi >= 0)
         {
            token = param[..semi].Trim();
            param = param[(semi + 1)..];
         }
         else
         {
            token = param.Trim();
            param = default;
         }

         if (token.Length >= 2 && (token[0] == 'q' || token[0] == 'Q') && token[1] == '=')
         {
            var valueSpan = token[2..].Trim();

            if (double.TryParse(valueSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
                && parsed is >= 0.0 and <= 1.0)
            {
               quality = parsed;
               return true;
            }

            return false;
         }
      }

      return true;
   }
}
