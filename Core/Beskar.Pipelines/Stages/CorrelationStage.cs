using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Dispatch;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Propagates or generates a fast monotonic hex correlation identifier and echoes it on outgoing transport metadata.
/// </summary>
[PipelineStage(100)]
public sealed class CorrelationStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
{
   /// <summary>Default correlation metadata or header key.</summary>
   public const string HeaderName = "X-Correlation-Id";

   /// <inheritdoc />
   public ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      PipelineContextHelper.ApplyCorrelation(context);
      return next.InvokeAsync(request, context, ct);
   }
}
