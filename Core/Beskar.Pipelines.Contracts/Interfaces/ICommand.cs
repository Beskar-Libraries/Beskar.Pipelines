namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Marker contract for a state-changing command producing a typed <typeparamref name="TResponse"/>.
/// </summary>
public interface ICommand<TResponse>;
