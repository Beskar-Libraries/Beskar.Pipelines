using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Observability;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Compile-time conditional transient retry stage retrying <see cref="PipelineErrorKind.Unavailable"/> failures with exponential backoff.
/// </summary>
[PipelineStage(240, RequiresAttribute = typeof(PipelineRetryAttribute))]
public sealed class RetryStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
   where TResponse : IPipelineFailureFactory<TResponse>, IPipelineResultInspectable
{
   private readonly TimeProvider _timeProvider;
   private readonly PipelineMetrics? _metrics;

   /// <summary>Initializes a new <see cref="RetryStage{TRequest, TResponse}"/>.</summary>
   public RetryStage(TimeProvider timeProvider, PipelineMetrics? metrics = null)
   {
      ArgumentNullException.ThrowIfNull(timeProvider);

      _timeProvider = timeProvider;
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
      var policy = context.RetryPolicy;
      var maxAttempts = policy?.MaxAttempts ?? 1;
      var baseDelayMs = policy?.BaseDelayMilliseconds ?? 0;

      ct.ThrowIfCancellationRequested();
      var first = next.InvokeAsync(request, context, ct);

      if (first.IsCompletedSuccessfully)
      {
         var response = first.Result;

         if (maxAttempts <= 1 || !ShouldRetry(in response))
         {
            return new ValueTask<TResponse>(response);
         }

         return RetryLoopAsync(request, context, next, maxAttempts, baseDelayMs, firstPending: default, firstCompleted: true, ct);
      }

      return RetryLoopAsync(request, context, next, maxAttempts, baseDelayMs, first, firstCompleted: false, ct);
   }

   private async ValueTask<TResponse> RetryLoopAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      int maxAttempts,
      int baseDelayMs,
      ValueTask<TResponse> firstPending,
      bool firstCompleted,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      var attempt = 1;

      if (!firstCompleted)
      {
         var firstResponse = await firstPending.ConfigureAwait(false);

         if (attempt >= maxAttempts || !ShouldRetry(in firstResponse))
         {
            return firstResponse;
         }
      }

      while (true)
      {
         _metrics?.RecordRetry();

         if (baseDelayMs > 0)
         {
            var multiplier = 1 << Math.Min(attempt - 1, 10);
            var delay = TimeSpan.FromMilliseconds((long)baseDelayMs * multiplier);
            await Task.Delay(delay, _timeProvider, ct).ConfigureAwait(false);
         }

         attempt++;
         ct.ThrowIfCancellationRequested();

         var response = await next.InvokeAsync(request, context, ct).ConfigureAwait(false);

         if (attempt >= maxAttempts || !ShouldRetry(in response))
         {
            return response;
         }
      }
   }

   private static bool ShouldRetry(in TResponse response)
      => response.TryGetError(out var error) && error.Kind == PipelineErrorKind.Unavailable;
}
