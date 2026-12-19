using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Observability;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Compile-time conditional bulkhead stage enforcing maximum concurrent in-flight executions with a zero-allocation sync fast path.
/// </summary>
[PipelineStage(350, RequiresAttribute = typeof(ConcurrencyLimitAttribute))]
public sealed class ConcurrencyLimitStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
   where TResponse : IPipelineFailureFactory<TResponse>
{
   private readonly IConcurrencyLimiter _limiter;
   private readonly IPipelineLocalizer _localizer;
   private readonly PipelineMetrics? _metrics;

   /// <summary>Initializes a new <see cref="ConcurrencyLimitStage{TRequest, TResponse}"/>.</summary>
   public ConcurrencyLimitStage(
      IConcurrencyLimiter limiter,
      IPipelineLocalizer localizer,
      PipelineMetrics? metrics = null)
   {
      ArgumentNullException.ThrowIfNull(limiter);
      ArgumentNullException.ThrowIfNull(localizer);

      _limiter = limiter;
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
      var policy = context.ConcurrencyLimitPolicy;

      if (policy is null)
      {
         return next.InvokeAsync(request, context, ct);
      }

      if (!_limiter.TryEnter(policy.Bucket, policy.MaxConcurrent))
      {
         context.SuppressRetry = true;
         _metrics?.RecordConcurrencyRejection();
         context.Transport.SetResponseMetadata("Retry-After", "1");
         var message = _localizer.GetString(context.Language, "pipeline.concurrency_exceeded");
         return ValueTask.FromResult(TResponse.FromError(PipelineError.Unavailable("pipeline.concurrency_exceeded", message, retryAfterSeconds: 1)));
      }

      ValueTask<TResponse> pending;

      try
      {
         pending = next.InvokeAsync(request, context, ct);
      }
      catch
      {
         _limiter.Exit(policy.Bucket);
         throw;
      }

      if (pending.IsCompletedSuccessfully)
      {
         var result = pending.Result;
         _limiter.Exit(policy.Bucket);
         return new ValueTask<TResponse>(result);
      }

      return AwaitAndExitAsync(policy.Bucket, pending);
   }

   private async ValueTask<TResponse> AwaitAndExitAsync(string bucket, ValueTask<TResponse> pending)
   {
      try
      {
         return await pending.ConfigureAwait(false);
      }
      finally
      {
         _limiter.Exit(bucket);
      }
   }
}
