using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Dispatch;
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
   private readonly ITokenAuthenticator _authenticator;
   private readonly HmacAuthOptions _options;
   private readonly IPipelineLocalizer _localizer;
   private readonly PipelineMetrics? _metrics;
   private readonly TimeProvider? _timeProvider;
   private readonly ITokenRevocationStore? _revocationStore;

   /// <summary>Initializes a new <see cref="AuthorizationStage{TRequest, TResponse}"/>.</summary>
   public AuthorizationStage(
      ITokenAuthenticator authenticator,
      HmacAuthOptions options,
      IPipelineLocalizer localizer,
      PipelineMetrics? metrics = null,
      TimeProvider? timeProvider = null,
      ITokenRevocationStore? revocationStore = null)
   {
      ArgumentNullException.ThrowIfNull(authenticator);
      ArgumentNullException.ThrowIfNull(options);
      ArgumentNullException.ThrowIfNull(localizer);

      _authenticator = authenticator;
      _options = options;
      _localizer = localizer;
      _metrics = metrics;
      _timeProvider = timeProvider;
      _revocationStore = revocationStore;
   }

   /// <inheritdoc />
   public ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      if (!PipelineContextHelper.TryAuthorizeCore(
         context,
         _authenticator,
         _options,
         _localizer,
         _metrics,
         context.AuthorizationRequirement,
         out var error,
         _timeProvider,
         _revocationStore))
      {
         return ValueTask.FromResult(TResponse.FromError(in error));
      }

      return next.InvokeAsync(request, context, ct);
   }
}
