using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Handles a streaming <typeparamref name="TQuery"/> yielding <typeparamref name="TItem"/> values over SSE, WebSockets, or in-memory streams.
/// </summary>
public interface IStreamQueryHandler<in TQuery, out TItem>
   where TQuery : IStreamQuery<TItem>
{
   /// <summary>Streams <typeparamref name="TItem"/> items for <paramref name="query"/> using <paramref name="context"/>.</summary>
   public IAsyncEnumerable<TItem> HandleAsync(
      TQuery query,
      PipelineContext context,
      CancellationToken ct = default);
}
