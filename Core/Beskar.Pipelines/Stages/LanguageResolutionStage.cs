using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Dispatch;
using Beskar.Pipelines.Localization;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Resolves caller language across explicit override metadata, transport cookies, <c>Accept-Language</c>, and fallback defaults.
/// </summary>
[PipelineStage(200)]
public sealed class LanguageResolutionStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
{
   private readonly LanguageOptions _options;

   /// <summary>Initializes a new <see cref="LanguageResolutionStage{TRequest, TResponse}"/>.</summary>
   public LanguageResolutionStage(LanguageOptions options)
   {
      ArgumentNullException.ThrowIfNull(options);

      _options = options;
   }

   /// <inheritdoc />
   public ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      PipelineContextHelper.ApplyLanguage(context, _options);
      return next.InvokeAsync(request, context, ct);
   }
}
