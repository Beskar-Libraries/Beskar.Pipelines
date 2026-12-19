using System.Collections.Concurrent;
using System.Globalization;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.Stages;

namespace Beskar.Pipelines.Dispatch;

/// <summary>
/// Shared fast correlation and language initialization helpers used by both request stages and streaming queries.
/// </summary>
public static class PipelineContextHelper
{
   private const int MaxCorrelationIdLength = 128;

   private static readonly ConcurrentDictionary<string, CultureInfo> CultureCache = new(StringComparer.OrdinalIgnoreCase);
   private static long _sequence = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() << 20;

   /// <summary>Ensures <see cref="PipelineContext.CorrelationId"/> is safely populated and written to response metadata.</summary>
   public static void ApplyCorrelation(PipelineContext context)
   {
      var correlationId = context.CorrelationId;

      if (!IsSafeCorrelationId(correlationId))
      {
         if (context.Transport.TryGetMetadata(CorrelationStage<object, object>.HeaderName, out var incoming)
            && IsSafeCorrelationId(incoming))
         {
            correlationId = incoming.Trim();
         }
         else
         {
            correlationId = NextFastId();
         }

         context.CorrelationId = correlationId;
      }

      context.Transport.SetResponseMetadata(CorrelationStage<object, object>.HeaderName, correlationId);
   }

   /// <summary>Resolves language and culture onto <paramref name="context"/> and writes <c>Content-Language</c> metadata.</summary>
   public static void ApplyLanguage(PipelineContext context, LanguageOptions? options)
   {
      if (options is null)
      {
         return;
      }

      var resolved = ResolveLanguage(context.Transport, options);
      context.Language = resolved;
      context.Culture = GetCachedCulture(resolved);

      if (!string.IsNullOrEmpty(options.ResponseHeaderName))
      {
         context.Transport.SetResponseMetadata(options.ResponseHeaderName, resolved);
      }
   }

   private static string ResolveLanguage(ITransportContext transport, LanguageOptions options)
   {
      ReadOnlySpan<string> supported = options.SupportedLanguages;

      if (!string.IsNullOrEmpty(options.OverrideMetadataKey)
         && transport.TryGetMetadata(options.OverrideMetadataKey, out var explicitLang)
         && !string.IsNullOrWhiteSpace(explicitLang))
      {
         var matched = AcceptLanguageParser.MatchSupported(explicitLang.AsSpan(), supported);

         if (matched is not null)
         {
            return matched;
         }
      }

      if (!string.IsNullOrEmpty(options.CookieName)
         && transport.TryGetFeature<ICookieTransport>(out var cookies)
         && cookies.TryGetCookie(options.CookieName, out var cookieLang)
         && !string.IsNullOrWhiteSpace(cookieLang))
      {
         var matched = AcceptLanguageParser.MatchSupported(cookieLang.AsSpan(), supported);

         if (matched is not null)
         {
            return matched;
         }
      }

      if (!string.IsNullOrEmpty(options.AcceptLanguageHeaderName)
         && transport.TryGetMetadata(options.AcceptLanguageHeaderName, out var acceptHeader)
         && !string.IsNullOrWhiteSpace(acceptHeader))
      {
         var matched = AcceptLanguageParser.Negotiate(acceptHeader.AsSpan(), supported);

         if (matched is not null)
         {
            return matched;
         }
      }

      return options.DefaultLanguage;
   }

   private static CultureInfo GetCachedCulture(string language)
      => CultureCache.GetOrAdd(language, static lang =>
      {
         try
         {
            return CultureInfo.GetCultureInfo(lang);
         }
         catch (CultureNotFoundException)
         {
            return CultureInfo.InvariantCulture;
         }
      });

   private static bool IsSafeCorrelationId(string? value)
   {
      if (string.IsNullOrWhiteSpace(value))
      {
         return false;
      }

      var span = value.AsSpan().Trim();

      if (span.IsEmpty || span.Length > MaxCorrelationIdLength)
      {
         return false;
      }

      for (var i = 0; i < span.Length; i++)
      {
         var ch = span[i];

         if (ch < ' ' || ch == '\x7F')
         {
            return false;
         }
      }

      return true;
   }

   private static string NextFastId()
   {
      var value = (ulong)Interlocked.Increment(ref _sequence);

      return string.Create(16, value, static (span, state) =>
      {
         const string hex = "0123456789abcdef";

         for (var i = 15; i >= 0; i--)
         {
            span[i] = hex[(int)(state & 0xF)];
            state >>= 4;
         }
      });
   }
}
