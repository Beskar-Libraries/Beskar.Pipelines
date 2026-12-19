using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Observability;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Compile-time conditional authorization stage validating Bearer headers or session cookies and enforcing roles and scopes.
/// Wired only for requests decorated with <see cref="AuthorizeAttribute"/>.
/// </summary>
[PipelineStage(300, RequiresAttribute = typeof(AuthorizeAttribute), HonorAllowAnonymous = true)]
public sealed class AuthorizationStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
   where TResponse : IPipelineFailureFactory<TResponse>
{
   private const string BearerPrefix = "Bearer ";

   private readonly ITokenAuthenticator _authenticator;
   private readonly HmacAuthOptions _options;
   private readonly IPipelineLocalizer _localizer;
   private readonly PipelineMetrics? _metrics;

   /// <summary>Initializes a new <see cref="AuthorizationStage{TRequest, TResponse}"/>.</summary>
   public AuthorizationStage(
      ITokenAuthenticator authenticator,
      HmacAuthOptions options,
      IPipelineLocalizer localizer,
      PipelineMetrics? metrics = null)
   {
      ArgumentNullException.ThrowIfNull(authenticator);
      ArgumentNullException.ThrowIfNull(options);
      ArgumentNullException.ThrowIfNull(localizer);

      _authenticator = authenticator;
      _options = options;
      _localizer = localizer;
      _metrics = metrics;
   }

   /// <inheritdoc />
   public ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      if (!TryExtractToken(context.Transport, out var token))
      {
         _metrics?.RecordAuthFailure();
         var msg = _localizer.GetString(context.Language, "auth.unauthorized");
         return ValueTask.FromResult(TResponse.FromError(PipelineError.Unauthorized("auth.unauthorized", msg)));
      }

      if (!_authenticator.TryAuthenticate(token, out var principal))
      {
         _metrics?.RecordAuthFailure();
         var msg = _localizer.GetString(context.Language, "auth.invalid_token");
         return ValueTask.FromResult(TResponse.FromError(PipelineError.Unauthorized("auth.invalid_token", msg)));
      }

      context.Principal = principal;

      var requirement = context.AuthorizationRequirement;

      if (requirement is not null)
      {
         if (!principal.HasAnyRole(requirement.Roles.Span) || !principal.HasAllScopes(requirement.Scopes.Span))
         {
            _metrics?.RecordAuthFailure();
            var msg = _localizer.GetString(context.Language, "auth.forbidden");
            return ValueTask.FromResult(TResponse.FromError(PipelineError.Forbidden("auth.forbidden", msg)));
         }
      }

      return next.InvokeAsync(request, context, ct);
   }

   private bool TryExtractToken(ITransportContext transport, out ReadOnlySpan<char> token)
   {
      if (!string.IsNullOrEmpty(_options.AuthorizationHeaderName)
         && transport.TryGetMetadata(_options.AuthorizationHeaderName, out var authHeader)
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

      if (!string.IsNullOrEmpty(_options.CookieName)
         && transport.TryGetFeature<ICookieTransport>(out var cookies)
         && cookies.TryGetCookie(_options.CookieName, out var cookieToken)
         && !string.IsNullOrWhiteSpace(cookieToken))
      {
         token = cookieToken.AsSpan().Trim();
         return true;
      }

      if (!string.IsNullOrEmpty(_options.FallbackTokenMetadataKey)
         && transport.TryGetMetadata(_options.FallbackTokenMetadataKey, out var fallbackToken)
         && !string.IsNullOrWhiteSpace(fallbackToken))
      {
         token = fallbackToken.AsSpan().Trim();
         return true;
      }

      token = default;
      return false;
   }
}
