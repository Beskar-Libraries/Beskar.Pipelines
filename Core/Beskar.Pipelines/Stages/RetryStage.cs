using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Observability;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Compile-time conditional transient retry stage retrying <see cref="PipelineErrorKind.Unavailable"/> failures with exponential backoff and bounded jitter.
/// </summary>
[PipelineStage(490, RequiresAttribute = typeof(PipelineRetryAttribute))]
public sealed class RetryStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
   where TResponse : IPipelineFailureFactory<TResponse>, IPipelineResultInspectable
{
   private const long MaxDelayMilliseconds = 86_400_000L;

   private readonly TimeProvider _timeProvider;
   private readonly PipelineMetrics? _metrics;
   private readonly Func<int, int> _jitterProvider;

   /// <summary>Initializes a new <see cref="RetryStage{TRequest, TResponse}"/>.</summary>
   public RetryStage(
      TimeProvider timeProvider,
      PipelineMetrics? metrics = null,
      Func<int, int>? jitterProvider = null)
   {
      ArgumentNullException.ThrowIfNull(timeProvider);

      _timeProvider = timeProvider;
      _metrics = metrics;
      _jitterProvider = jitterProvider ?? DefaultJitter;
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

      if (maxAttempts <= 1)
      {
         return next.InvokeAsync(request, context, ct);
      }

      var baseDelayMs = policy?.BaseDelayMilliseconds ?? 0;
      var maxJitterMs = policy?.MaxJitterMilliseconds ?? -1;

      ct.ThrowIfCancellationRequested();
      var first = next.InvokeAsync(request, context, ct);

      if (first.IsCompletedSuccessfully)
      {
         var response = first.Result;

         if (!ShouldRetry(in response, context))
         {
            return new ValueTask<TResponse>(response);
         }

         return RetryLoopAsync(request, context, next, maxAttempts, baseDelayMs, maxJitterMs, firstPending: default, firstCompleted: true, ct);
      }

      return RetryLoopAsync(request, context, next, maxAttempts, baseDelayMs, maxJitterMs, first, firstCompleted: false, ct);
   }

   private async ValueTask<TResponse> RetryLoopAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      int maxAttempts,
      int baseDelayMs,
      int maxJitterMs,
      ValueTask<TResponse> firstPending,
      bool firstCompleted,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      var attempt = 1;

      if (!firstCompleted)
      {
         var firstResponse = await firstPending.ConfigureAwait(false);

         if (attempt >= maxAttempts || !ShouldRetry(in firstResponse, context))
         {
            return firstResponse;
         }
      }

      while (true)
      {
         _metrics?.RecordRetry();

         if (baseDelayMs > 0 || maxJitterMs > 0)
         {
            var delay = ComputeRetryDelay(attempt, baseDelayMs, maxJitterMs);
            await Task.Delay(delay, _timeProvider, ct).ConfigureAwait(false);
         }

         attempt++;
         ct.ThrowIfCancellationRequested();

         var response = await next.InvokeAsync(request, context, ct).ConfigureAwait(false);

         if (attempt >= maxAttempts || !ShouldRetry(in response, context))
         {
            return response;
         }
      }
   }

   private TimeSpan ComputeRetryDelay(int attempt, int baseDelayMs, int maxJitterMs)
   {
      var safeBaseMs = Math.Max(0L, (long)baseDelayMs);
      var multiplier = 1L << Math.Min(attempt - 1, 10);
      var backoffMs = Math.Min(MaxDelayMilliseconds, safeBaseMs * multiplier);

      if (maxJitterMs == 0)
      {
         return TimeSpan.FromMilliseconds(backoffMs);
      }

      var jitterBound = maxJitterMs > 0
         ? Math.Min(maxJitterMs, int.MaxValue - 1)
         : (int)Math.Min(int.MaxValue - 1, Math.Max(1L, backoffMs / 4));

      var jitterMs = jitterBound > 0
         ? Math.Clamp(_jitterProvider(jitterBound + 1), 0, jitterBound)
         : 0;

      var totalMs = Math.Min(MaxDelayMilliseconds, backoffMs + jitterMs);
      return TimeSpan.FromMilliseconds(totalMs);
   }

   private static int DefaultJitter(int maxExclusive)
      => Random.Shared.Next(maxExclusive);

   private static bool ShouldRetry(in TResponse response, PipelineContext context)
   {
      // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
      if (response is null || context.SuppressRetry)
      {
         return false;
      }

      if (!response.TryGetError(out var error) || error.Kind != PipelineErrorKind.Unavailable)
      {
         return false;
      }

      return !string.Equals(error.Code, "pipeline.concurrency_exceeded", StringComparison.Ordinal)
         && !string.Equals(error.Code, "feature.disabled", StringComparison.Ordinal);
   }
}
