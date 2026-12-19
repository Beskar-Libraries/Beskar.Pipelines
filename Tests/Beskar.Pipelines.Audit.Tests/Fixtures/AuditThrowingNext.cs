using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public readonly struct AuditThrowingNext<TRequest, TResponse>(Func<ValueTask<TResponse>> callback)
   : IPipelineNext<TRequest, TResponse>
{
   public ValueTask<TResponse> InvokeAsync(TRequest request, PipelineContext context, CancellationToken ct)
      => callback();
}
