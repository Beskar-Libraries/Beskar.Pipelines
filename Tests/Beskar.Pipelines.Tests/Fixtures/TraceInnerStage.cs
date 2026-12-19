using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[PipelineStage(470, Pipelines = ["trace"])]
public sealed class TraceInnerStage<TRequest, TResponse>(StageTraceLog? trace = null)
   : IPipelineStage<TRequest, TResponse>
{
   public async ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      trace?.Events.Enqueue("inner:before");
      var result = await next.InvokeAsync(request, context, ct).ConfigureAwait(false);
      trace?.Events.Enqueue("inner:after");
      return result;
   }
}
