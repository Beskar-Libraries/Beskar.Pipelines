using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Dispatch;

/// <summary>
/// Allocation-free struct continuation chaining an <see cref="IPipelineStage{TRequest, TResponse}"/> onto a nested continuation.
/// </summary>
public readonly struct StagePipelineInvoker<TRequest, TResponse, TStage, TNext>(TStage stage, TNext next)
   : IPipelineNext<TRequest, TResponse>
   where TStage : IPipelineStage<TRequest, TResponse>
   where TNext : struct, IPipelineNext<TRequest, TResponse>
{
   /// <inheritdoc />
   public ValueTask<TResponse> InvokeAsync(TRequest request, PipelineContext context, CancellationToken ct)
      => stage.ExecuteAsync(request, context, next, ct);
}
