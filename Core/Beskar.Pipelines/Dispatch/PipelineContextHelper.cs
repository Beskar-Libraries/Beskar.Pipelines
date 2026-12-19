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
      if (!TryNormalizeCorrelationId(context.CorrelationId, out var correlationId))
      {
         if (!context.Transport.TryGetMetadata(CorrelationStage<object, object>.HeaderName, out var incoming)
            || !TryNormalizeCorrelationId(incoming, out correlationId))
         {
            correlationId = NextFastId();
         }
      }

      if (!ReferenceEquals(context.CorrelationId, correlationId))
      {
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
      var timeProvider = services.GetService<TimeProvider>();
      var revocationStore = services.GetService<ITokenRevocationStore>();

      return TryAuthorizeCore(context, authenticator, options, localizer, metrics, requirement, out error, timeProvider, revocationStore);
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

   /// <summary>Notifies all registered <see cref="IPipelineAuthorizationFailureObserver"/> instances of a pre-dispatch authorization failure.</summary>
   public static async ValueTask NotifyAuthorizationFailureAsync<TRequest>(
      PipelineContext context,
      IServiceProvider services,
      string requestName,
      PipelineError error,
      CancellationToken ct)
   {
      ArgumentNullException.ThrowIfNull(context);
      ArgumentNullException.ThrowIfNull(services);

      var observers = services.GetService<IEnumerable<IPipelineAuthorizationFailureObserver>>();

      if (observers is null)
      {
         return;
      }

      context.RequestServices ??= services;

      if (string.IsNullOrEmpty(context.RequestName))
      {
         context.RequestName = requestName;
      }

      foreach (var observer in observers)
      {
         await observer.OnAuthorizationFailedAsync<TRequest>(requestName, error, context, ct).ConfigureAwait(false);
      }
   }

   internal static bool TryAuthorizeCore(
      PipelineContext context,
      ITokenAuthenticator authenticator,
      HmacAuthOptions options,
      IPipelineLocalizer localizer,
      PipelineMetrics? metrics,
      AuthorizationRequirement? requirement,
      out PipelineError error,
      TimeProvider? timeProvider = null,
      ITokenRevocationStore? revocationStore = null)
   {
      PipelinePrincipal principal;

      if (context.IsAuthenticated)
      {
         principal = context.Principal;
         var now = (timeProvider ?? TimeProvider.System).GetUtcNow();

         if (principal.ExpiresAtUtc <= now
            || (revocationStore is not null && !string.IsNullOrEmpty(principal.TokenId) && revocationStore.IsRevoked(principal.TokenId)))
         {
            context.Principal = PipelinePrincipal.Anonymous;
            metrics?.RecordAuthFailure();
            var msg = localizer.GetString(context.Language, "auth.invalid_token");
            error = PipelineError.Unauthorized("auth.invalid_token", msg);
            return false;
         }
      }
      else
      {
         if (!TryExtractToken(context.Transport, options, out var token, out var fromCookie))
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

         if (fromCookie
            && options.EnforceCookieCsrfProtection
            && context.Transport.TryGetFeature<IHttpRequestMetadata>(out var httpMeta)
            && IsUnsafeHttpMethod(httpMeta.HttpMethod)
            && !IsAllowedCookieWriteOrigin(context.Transport, httpMeta, options))
         {
            metrics?.RecordAuthFailure();
            var msg = localizer.GetString(context.Language, "auth.csrf_rejected");
            error = PipelineError.Forbidden("auth.csrf_rejected", msg);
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
      out ReadOnlySpan<char> token,
      out bool fromCookie)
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
               fromCookie = false;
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
         fromCookie = true;
         return true;
      }

      if (!string.IsNullOrEmpty(options.FallbackTokenMetadataKey)
         && transport.TryGetMetadata(options.FallbackTokenMetadataKey, out var fallbackToken)
         && !string.IsNullOrWhiteSpace(fallbackToken))
      {
         token = fallbackToken.AsSpan().Trim();
         fromCookie = false;
         return true;
      }

      token = default;
      fromCookie = false;
      return false;
   }

   private static bool IsUnsafeHttpMethod(string? method)
   {
      if (string.IsNullOrWhiteSpace(method))
      {
         return false;
      }

      return !string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
         && !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase)
         && !string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase)
         && !string.Equals(method, "TRACE", StringComparison.OrdinalIgnoreCase);
   }

   private static bool IsAllowedCookieWriteOrigin(
      ITransportContext transport,
      IHttpRequestMetadata httpMeta,
      HmacAuthOptions options)
   {
      var hasFetchSite = transport.TryGetMetadata("Sec-Fetch-Site", out var rawFetchSite)
         && !string.IsNullOrWhiteSpace(rawFetchSite);

      var hasOrigin = transport.TryGetMetadata("Origin", out var rawOrigin)
         && !string.IsNullOrWhiteSpace(rawOrigin);

      if (hasOrigin)
      {
         var origin = rawOrigin!.AsSpan().Trim();

         if (origin.Equals("null", StringComparison.OrdinalIgnoreCase))
         {
            return false;
         }

         if (!IsMatchingOwnOrigin(origin, httpMeta) && !IsExplicitlyAllowedOrigin(origin, options.AllowedCookieOrigins))
         {
            return false;
         }
      }

      if (hasFetchSite)
      {
         var fetchSite = rawFetchSite!.AsSpan().Trim();

         if (fetchSite.Equals("same-origin", StringComparison.OrdinalIgnoreCase)
            || fetchSite.Equals("none", StringComparison.OrdinalIgnoreCase))
         {
            return true;
         }

         return hasOrigin && IsExplicitlyAllowedOrigin(rawOrigin!.AsSpan().Trim(), options.AllowedCookieOrigins);
      }

      if (hasOrigin)
      {
         return true;
      }

      return !options.RequireBrowserOriginHeadersForCookieWrites;
   }

   private static bool IsMatchingOwnOrigin(ReadOnlySpan<char> origin, IHttpRequestMetadata httpMeta)
   {
      if (string.IsNullOrWhiteSpace(httpMeta.Scheme) || string.IsNullOrWhiteSpace(httpMeta.Host))
      {
         return false;
      }

      var scheme = httpMeta.Scheme.AsSpan();
      var host = httpMeta.Host.AsSpan();
      var expectedLength = scheme.Length + 3 + host.Length;

      if (origin.Length != expectedLength)
      {
         return false;
      }

      return origin[..scheme.Length].Equals(scheme, StringComparison.OrdinalIgnoreCase)
         && origin.Slice(scheme.Length, 3).Equals("://", StringComparison.Ordinal)
         && origin[(scheme.Length + 3)..].Equals(host, StringComparison.OrdinalIgnoreCase);
   }

   private static bool IsExplicitlyAllowedOrigin(ReadOnlySpan<char> origin, string[]? allowedOrigins)
   {
      if (allowedOrigins is null || allowedOrigins.Length == 0)
      {
         return false;
      }

      var normalizedOrigin = origin.TrimEnd('/');

      for (var i = 0; i < allowedOrigins.Length; i++)
      {
         var allowed = allowedOrigins[i];

         if (!string.IsNullOrWhiteSpace(allowed)
            && normalizedOrigin.Equals(allowed.AsSpan().Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
         {
            return true;
         }
      }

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

   private static bool TryNormalizeCorrelationId(string? value, out string normalized)
   {
      if (string.IsNullOrEmpty(value))
      {
         normalized = string.Empty;
         return false;
      }

      var span = value.AsSpan().Trim(' ');

      if (span.IsEmpty || span.Length > MaxCorrelationIdLength)
      {
         normalized = string.Empty;
         return false;
      }

      for (var i = 0; i < span.Length; i++)
      {
         var ch = span[i];

         if (ch is < '\x21' or > '\x7E')
         {
            normalized = string.Empty;
            return false;
         }
      }

      normalized = span.Length == value.Length ? value : new string(span);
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
