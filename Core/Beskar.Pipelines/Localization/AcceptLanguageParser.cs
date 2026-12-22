using System.Globalization;

namespace Beskar.Pipelines.Localization;

/// <summary>
/// Zero-allocation RFC 9110 <c>Accept-Language</c> negotiator matching weighted language tags against supported languages.
/// </summary>
public static class AcceptLanguageParser
{
   private const int MaxHeaderLength = 2048;
   private const int MaxItems = 32;
   private const int MaxSubtagSteps = 8;

   /// <summary>Resolves the highest-weighted supported language from <paramref name="headerValue"/>, or <see langword="null"/> when none match.</summary>
   public static string? Negotiate(ReadOnlySpan<char> headerValue, ReadOnlySpan<string> supportedLanguages)
   {
      if (headerValue.IsEmpty || supportedLanguages.IsEmpty)
      {
         return null;
      }

      if (headerValue.Length > MaxHeaderLength)
      {
         headerValue = headerValue[..MaxHeaderLength];
      }

      if (headerValue.IndexOfAny(',', ';') < 0)
      {
         return MatchSupported(headerValue, supportedLanguages);
      }

      var count = supportedLanguages.Length;
      Span<double> scores = count <= 64 ? stackalloc double[count] : new double[count];
      Span<int> order = count <= 64 ? stackalloc int[count] : new int[count];
      scores.Fill(-1.0);
      order.Fill(int.MaxValue);

      var itemIndex = 0;

      while (!headerValue.IsEmpty && itemIndex < MaxItems)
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

         itemIndex++;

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

         if (quality <= 0.0)
         {
            MarkExcluded(tag, supportedLanguages, scores);
            continue;
         }

         var matchedIndex = MatchSupportedIndex(tag, supportedLanguages);

         if (matchedIndex >= 0 && scores[matchedIndex] > -1.5 && quality > scores[matchedIndex])
         {
            scores[matchedIndex] = quality;
            order[matchedIndex] = itemIndex;
         }
      }

      var bestIdx = -1;
      var bestQuality = 0.0;
      var bestOrder = int.MaxValue;

      for (var i = 0; i < count; i++)
      {
         var q = scores[i];

         if (q <= 0.0)
         {
            continue;
         }

         if (q > bestQuality || (q == bestQuality && order[i] < bestOrder))
         {
            bestQuality = q;
            bestOrder = order[i];
            bestIdx = i;
         }
      }

      return bestIdx >= 0 ? supportedLanguages[bestIdx] : null;
   }

   /// <summary>Matches a single language tag (exact or RFC 4647 right-to-left subtag fallback, such as <c>"zh-Hans-CN"</c> -> <c>"zh-Hans"</c> -> <c>"zh"</c>) against <paramref name="supportedLanguages"/>.</summary>
   public static string? MatchSupported(ReadOnlySpan<char> tag, ReadOnlySpan<string> supportedLanguages)
   {
      var index = MatchSupportedIndex(tag, supportedLanguages);
      return index >= 0 ? supportedLanguages[index] : null;
   }

   private static int MatchSupportedIndex(ReadOnlySpan<char> tag, ReadOnlySpan<string> supportedLanguages)
   {
      tag = tag.Trim();

      if (tag.IsEmpty || tag.Equals("*", StringComparison.Ordinal))
      {
         return -1;
      }

      var candidate = tag;
      var steps = 0;

      while (steps++ < MaxSubtagSteps)
      {
         for (var i = 0; i < supportedLanguages.Length; i++)
         {
            if (candidate.Equals(supportedLanguages[i].AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
               return i;
            }
         }

         var dash = candidate.LastIndexOf('-');

         if (dash <= 0)
         {
            break;
         }

         candidate = candidate[..dash];
      }

      candidate = tag;
      steps = 0;

      while (steps++ < MaxSubtagSteps)
      {
         for (var i = 0; i < supportedLanguages.Length; i++)
         {
            var sup = supportedLanguages[i].AsSpan();

            if (sup.Length > candidate.Length
               && sup[candidate.Length] == '-'
               && sup[..candidate.Length].Equals(candidate, StringComparison.OrdinalIgnoreCase))
            {
               return i;
            }
         }

         var dash = candidate.LastIndexOf('-');

         if (dash <= 0)
         {
            break;
         }

         candidate = candidate[..dash];
      }

      return -1;
   }

   private static void MarkExcluded(
      ReadOnlySpan<char> tag,
      ReadOnlySpan<string> supportedLanguages,
      Span<double> scores)
   {
      tag = tag.Trim();

      if (tag.IsEmpty)
      {
         return;
      }

      if (tag.Equals("*", StringComparison.Ordinal))
      {
         for (var i = 0; i < supportedLanguages.Length; i++)
         {
            if (scores[i] < 0.0)
            {
               scores[i] = -2.0;
            }
         }

         return;
      }

      for (var i = 0; i < supportedLanguages.Length; i++)
      {
         var sup = supportedLanguages[i].AsSpan();

         if (sup.Equals(tag, StringComparison.OrdinalIgnoreCase)
            || (sup.Length > tag.Length && sup[tag.Length] == '-' && sup[..tag.Length].Equals(tag, StringComparison.OrdinalIgnoreCase)))
         {
            scores[i] = -2.0;
         }
      }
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

         if (token.Length >= 2 && (token[0] == 'q' || token[0] == 'Q'))
         {
            var afterQ = token[1..].TrimStart();

            if (afterQ.Length >= 1 && afterQ[0] == '=')
            {
               var valueSpan = afterQ[1..].Trim();

               if (double.TryParse(valueSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
                  && parsed is >= 0.0 and <= 1.0)
               {
                  quality = parsed;
                  return true;
               }

               return false;
            }
         }
      }

      return true;
   }
}
