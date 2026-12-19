using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[PipelineStage(460, ExcludedPipelines = ["public"])]
public sealed class TestPublicExcludedStage<TRequest, TResponse>(StageTraceLog? trace = null) : IPipelineStage<TRequest, TResponse>
{
   public ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      trace?.Events.Enqueue("non-public-stage");
      return next.InvokeAsync(request, context, ct);
   }
}
