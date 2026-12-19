using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public readonly struct DelegatePipelineNext<TRequest, TResponse>(
   Func<TRequest, PipelineContext, CancellationToken, ValueTask<TResponse>> callback)
   : IPipelineNext<TRequest, TResponse>
{
   public ValueTask<TResponse> InvokeAsync(TRequest request, PipelineContext context, CancellationToken ct)
      => callback(request, context, ct);
}
