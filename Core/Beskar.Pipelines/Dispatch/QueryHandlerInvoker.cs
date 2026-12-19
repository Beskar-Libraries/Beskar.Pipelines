using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Dispatch;

/// <summary>
/// Allocation-free terminal continuation invoking an <see cref="IQueryHandler{TQuery, TResponse}"/> directly.
/// </summary>
public readonly struct QueryHandlerInvoker<TQuery, TResponse>(IQueryHandler<TQuery, TResponse> handler)
   : IPipelineNext<TQuery, TResponse>
   where TQuery : IQuery<TResponse>
{
   /// <inheritdoc />
   public ValueTask<TResponse> InvokeAsync(TQuery request, PipelineContext context, CancellationToken ct)
      => handler.HandleAsync(request, context, ct);
}
