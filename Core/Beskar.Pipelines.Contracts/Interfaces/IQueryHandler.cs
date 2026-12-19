using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Handles a single <typeparamref name="TQuery"/> within a compiled pipeline.
/// </summary>
public interface IQueryHandler<in TQuery, TResponse>
   where TQuery : IQuery<TResponse>
{
   /// <summary>Executes <paramref name="query"/> using <paramref name="context"/>.</summary>
   public ValueTask<TResponse> HandleAsync(
      TQuery query,
      PipelineContext context,
      CancellationToken ct = default);
}
