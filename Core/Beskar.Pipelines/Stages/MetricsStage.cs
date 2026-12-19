using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Observability;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Zero-allocation observability stage recording request counts and elapsed latency into <see cref="PipelineMetrics"/>.
/// </summary>
[PipelineStage(20)]
public sealed class MetricsStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
{
   private readonly TimeProvider _timeProvider;
   private readonly PipelineMetrics? _metrics;

   /// <summary>Initializes a new <see cref="MetricsStage{TRequest, TResponse}"/>.</summary>
   public MetricsStage(TimeProvider timeProvider, PipelineMetrics? metrics = null)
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
      if (_metrics is null)
      {
         return next.InvokeAsync(request, context, ct);
      }

      var start = context.StartedTimestamp != 0 ? context.StartedTimestamp : _timeProvider.GetTimestamp();
      ValueTask<TResponse> task;

      try
      {
         task = next.InvokeAsync(request, context, ct);
      }
      catch
      {
         _metrics.RecordRequest(_timeProvider.GetElapsedTime(start).TotalMilliseconds);
         throw;
      }

      if (task.IsCompletedSuccessfully)
      {
         _metrics.RecordRequest(_timeProvider.GetElapsedTime(start).TotalMilliseconds);
         return task;
      }

      return AwaitAndRecordAsync(task, start);
   }

   private async ValueTask<TResponse> AwaitAndRecordAsync(ValueTask<TResponse> pending, long start)
   {
      try
      {
         return await pending.ConfigureAwait(false);
      }
      finally
      {
         _metrics!.RecordRequest(_timeProvider.GetElapsedTime(start).TotalMilliseconds);
      }
   }
}
