using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[PipelineStage(5, Pipelines = ["trace"])]
public sealed class TraceOuterStage<TRequest, TResponse>(StageTraceLog? trace = null)
   : IPipelineStage<TRequest, TResponse>
{
   public async ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      trace?.Events.Enqueue("outer:before");
      var result = await next.InvokeAsync(request, context, ct).ConfigureAwait(false);
      trace?.Events.Enqueue("outer:after");
      return result;
   }
}
