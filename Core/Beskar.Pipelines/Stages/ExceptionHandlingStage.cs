using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Observability;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Outermost fault-boundary stage intercepting unhandled exceptions on <see cref="IPipelineFailureFactory{TSelf}"/> responses
/// with a zero-allocation synchronous completion fast path.
/// </summary>
[PipelineStage(10, OnlyWhenFailureFactory = true)]
public sealed class ExceptionHandlingStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
   where TResponse : IPipelineFailureFactory<TResponse>
{
   private readonly IPipelineLocalizer _localizer;
   private readonly PipelineMetrics? _metrics;
   private readonly IPipelineExceptionObserver? _observer;

   /// <summary>Initializes a new <see cref="ExceptionHandlingStage{TRequest, TResponse}"/>.</summary>
   public ExceptionHandlingStage(
      IPipelineLocalizer localizer,
      PipelineMetrics? metrics = null,
      IPipelineExceptionObserver? observer = null)
   {
      ArgumentNullException.ThrowIfNull(localizer);

      _localizer = localizer;
      _metrics = metrics;
      _observer = observer;
   }

   /// <inheritdoc />
   public ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      ValueTask<TResponse> task;

      try
      {
         task = next.InvokeAsync(request, context, ct);
      }
      catch (OperationCanceledException) when (ct.IsCancellationRequested)
      {
         throw;
      }
      catch (Exception ex)
      {
         return ValueTask.FromResult(HandleException(ex, context));
      }

      if (task.IsCompletedSuccessfully)
      {
         return task;
      }

      return AwaitAndShieldAsync(task, context, ct);
   }

   private async ValueTask<TResponse> AwaitAndShieldAsync(
      ValueTask<TResponse> pending,
      PipelineContext context,
      CancellationToken ct)
   {
      try
      {
         return await pending.ConfigureAwait(false);
      }
      catch (OperationCanceledException) when (ct.IsCancellationRequested)
      {
         throw;
      }
      catch (Exception ex)
      {
         return HandleException(ex, context);
      }
   }

   private TResponse HandleException(Exception ex, PipelineContext context)
   {
      _metrics?.RecordUnhandledException();

      if (_observer is not null)
      {
         try
         {
            _observer.OnException(ex, context.RequestName, context);
         }
         catch
         {
            // ignored
         }
      }

      var message = _localizer.GetString(context.Language, "unexpected");
      return TResponse.FromError(PipelineError.Unexpected("pipeline.unexpected", message));
   }
}
