using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Struct continuation contract passed between compile-time wired pipeline stages to eliminate delegate allocations.
/// </summary>
public interface IPipelineNext<in TRequest, TResponse>
{
   /// <summary>Invokes the next stage or terminal handler in the pipeline.</summary>
   public ValueTask<TResponse> InvokeAsync(
      TRequest request,
      PipelineContext context,
      CancellationToken ct);
}
