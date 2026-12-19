using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Open-generic pipeline stage composed at compile time via value-type <see cref="IPipelineNext{TRequest, TResponse}"/> continuations.
/// </summary>
public interface IPipelineStage<TRequest, TResponse>
{
   /// <summary>Executes this stage around <paramref name="next"/>.</summary>
   public ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>;
}
