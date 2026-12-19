using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Observability;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Compile-time conditional timeout stage wired only for requests decorated with <see cref="PipelineTimeoutAttribute"/>.
/// </summary>
[PipelineStage(220, RequiresAttribute = typeof(PipelineTimeoutAttribute))]
public sealed class TimeoutStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
   where TResponse : IPipelineFailureFactory<TResponse>
{
   private readonly TimeProvider _timeProvider;
   private readonly IPipelineLocalizer _localizer;
   private readonly PipelineMetrics? _metrics;

   /// <summary>Initializes a new <see cref="TimeoutStage{TRequest, TResponse}"/>.</summary>
   public TimeoutStage(
      TimeProvider timeProvider,
      IPipelineLocalizer localizer,
      PipelineMetrics? metrics = null)
   {
      ArgumentNullException.ThrowIfNull(timeProvider);
      ArgumentNullException.ThrowIfNull(localizer);

      _timeProvider = timeProvider;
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
      var timeoutMs = context.TimeoutMilliseconds;

      if (timeoutMs is null || timeoutMs.Value <= 0)
      {
         return next.InvokeAsync(request, context, ct);
      }

      ct.ThrowIfCancellationRequested();
      return ExecuteWithTimeoutAsync(timeoutMs.Value, request, context, next, ct);
   }

   private async ValueTask<TResponse> ExecuteWithTimeoutAsync<TNext>(
      int timeoutMs,
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(timeoutMs), _timeProvider);
      using var linked = ct.CanBeCanceled
         ? CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token)
         : null;

      var effectiveToken = linked?.Token ?? timeoutCts.Token;

      try
      {
         return await next.InvokeAsync(request, context, effectiveToken).ConfigureAwait(false);
      }
      catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
      {
         _metrics?.RecordTimeout();
         var message = _localizer.GetString(context.Language, "pipeline.timeout");
         return TResponse.FromError(PipelineError.Unavailable("pipeline.timeout", message));
      }
   }
}
