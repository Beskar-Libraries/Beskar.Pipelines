using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[PipelineStage(150, Pipelines = ["admin"])]
public sealed class TestAdminOnlyStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
{
   public ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      context.SetItem("admin-stage", "applied");
      return next.InvokeAsync(request, context, ct);
   }
}
