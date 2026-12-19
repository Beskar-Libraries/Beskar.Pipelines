using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Handles a single <typeparamref name="TCommand"/> within a compiled pipeline.
/// </summary>
public interface ICommandHandler<in TCommand, TResponse>
   where TCommand : ICommand<TResponse>
{
   /// <summary>Executes <paramref name="command"/> using <paramref name="context"/>.</summary>
   public ValueTask<TResponse> HandleAsync(
      TCommand command,
      PipelineContext context,
      CancellationToken ct = default);
}
