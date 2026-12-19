using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Observability;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Compile-time conditional validation stage invoking <see cref="IValidatable.TryValidate"/> with zero boxing on struct requests.
/// </summary>
[PipelineStage(320, RequiresInterface = typeof(IValidatable))]
public sealed class ValidationStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
   where TRequest : IValidatable
   where TResponse : IPipelineFailureFactory<TResponse>
{
   private readonly IPipelineLocalizer _localizer;
   private readonly PipelineMetrics? _metrics;

   /// <summary>Initializes a new <see cref="ValidationStage{TRequest, TResponse}"/>.</summary>
   public ValidationStage(IPipelineLocalizer localizer, PipelineMetrics? metrics = null)
   {
      ArgumentNullException.ThrowIfNull(localizer);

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
      if (!request.TryValidate(_localizer, context.Language, out var error))
      {
         _metrics?.RecordValidationFailure();
         return ValueTask.FromResult(TResponse.FromError(in error));
      }

      return next.InvokeAsync(request, context, ct);
   }
}
