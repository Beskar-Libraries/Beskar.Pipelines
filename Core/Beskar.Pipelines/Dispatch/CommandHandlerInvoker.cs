using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Dispatch;

/// <summary>
/// Allocation-free terminal continuation invoking an <see cref="ICommandHandler{TCommand, TResponse}"/> directly.
/// </summary>
public readonly struct CommandHandlerInvoker<TCommand, TResponse>(ICommandHandler<TCommand, TResponse> handler)
   : IPipelineNext<TCommand, TResponse>
   where TCommand : ICommand<TResponse>
{
   /// <inheritdoc />
   public ValueTask<TResponse> InvokeAsync(TCommand request, PipelineContext context, CancellationToken ct)
      => handler.HandleAsync(request, context, ct);
}
