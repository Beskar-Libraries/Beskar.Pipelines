using System.Collections.Concurrent;
using System.Globalization;
using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.Observability;
using Beskar.Pipelines.Stages;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Dispatch;

/// <summary>
/// Shared fast correlation and language initialization helpers used by both request stages and streaming queries.
/// </summary>
public static class PipelineContextHelper
{
   private const int MaxCorrelationIdLength = 128;
   private const string BearerPrefix = "Bearer ";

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

   /// <summary>Authenticates and authorizes <paramref name="context"/> against <paramref name="requirement"/> using registered pipeline auth services.</summary>
   public static bool TryAuthorize(
      PipelineContext context,
      IServiceProvider services,
      AuthorizationRequirement? requirement,
      out PipelineError error)
   {
      ArgumentNullException.ThrowIfNull(context);
      ArgumentNullException.ThrowIfNull(services);

      var authenticator = services.GetRequiredService<ITokenAuthenticator>();
      var options = services.GetRequiredService<HmacAuthOptions>();
      var localizer = services.GetRequiredService<IPipelineLocalizer>();
      var metrics = services.GetService<PipelineMetrics>();

      return TryAuthorizeCore(context, authenticator, options, localizer, metrics, requirement, out error);
   }

   /// <summary>Enforces <paramref name="requirement"/> on <paramref name="context"/>, throwing <see cref="PipelineAuthorizationException"/> on failure.</summary>
   public static void EnsureAuthorized(
      PipelineContext context,
      IServiceProvider services,
      AuthorizationRequirement? requirement)
   {
      if (!TryAuthorize(context, services, requirement, out var error))
      {
         throw new PipelineAuthorizationException(error);
      }
   }

   internal static bool TryAuthorizeCore(
      PipelineContext context,
      ITokenAuthenticator authenticator,
      HmacAuthOptions options,
      IPipelineLocalizer localizer,
      PipelineMetrics? metrics,
      AuthorizationRequirement? requirement,
      out PipelineError error)
   {
      PipelinePrincipal principal;

      if (context.IsAuthenticated)
      {
         principal = context.Principal;
      }
      else
      {
         if (!TryExtractToken(context.Transport, options, out var token))
         {
            metrics?.RecordAuthFailure();
            var msg = localizer.GetString(context.Language, "auth.unauthorized");
            error = PipelineError.Unauthorized("auth.unauthorized", msg);
            return false;
         }

         if (!authenticator.TryAuthenticate(token, out var authenticated))
         {
            metrics?.RecordAuthFailure();
            var msg = localizer.GetString(context.Language, "auth.invalid_token");
            error = PipelineError.Unauthorized("auth.invalid_token", msg);
            return false;
         }

         principal = authenticated;
         context.Principal = principal;
      }

      if (requirement is not null)
      {
         if (!principal.HasAnyRole(requirement.Roles.Span) || !principal.HasAllScopes(requirement.Scopes.Span))
         {
            metrics?.RecordAuthFailure();
            var msg = localizer.GetString(context.Language, "auth.forbidden");
            error = PipelineError.Forbidden("auth.forbidden", msg);
            return false;
         }
      }

      error = default;
      return true;
   }

   private static bool TryExtractToken(
      ITransportContext transport,
      HmacAuthOptions options,
      out ReadOnlySpan<char> token)
   {
      if (!string.IsNullOrEmpty(options.AuthorizationHeaderName)
         && transport.TryGetMetadata(options.AuthorizationHeaderName, out var authHeader)
         && !string.IsNullOrWhiteSpace(authHeader))
      {
         var span = authHeader.AsSpan().Trim();

         if (span.StartsWith(BearerPrefix.AsSpan(), StringComparison.OrdinalIgnoreCase))
         {
            var candidate = span[BearerPrefix.Length..].Trim();

            if (!candidate.IsEmpty)
            {
               token = candidate;
               return true;
            }
         }
      }

      if (!string.IsNullOrEmpty(options.CookieName)
         && transport.TryGetFeature<ICookieTransport>(out var cookies)
         && cookies.TryGetCookie(options.CookieName, out var cookieToken)
         && !string.IsNullOrWhiteSpace(cookieToken))
      {
         token = cookieToken.AsSpan().Trim();
         return true;
      }

      if (!string.IsNullOrEmpty(options.FallbackTokenMetadataKey)
         && transport.TryGetMetadata(options.FallbackTokenMetadataKey, out var fallbackToken)
         && !string.IsNullOrWhiteSpace(fallbackToken))
      {
         token = fallbackToken.AsSpan().Trim();
         return true;
      }

      token = default;
      return false;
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
