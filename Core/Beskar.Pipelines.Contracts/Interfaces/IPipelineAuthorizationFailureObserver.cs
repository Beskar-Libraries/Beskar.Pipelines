using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Optional observer notified whenever pre-binding or transport-level authorization rejects a request before pipeline dispatch.
/// </summary>
public interface IPipelineAuthorizationFailureObserver
{
   /// <summary>Called when authorization fails before request binding or handler execution.</summary>
   public ValueTask OnAuthorizationFailedAsync<TRequest>(
      string requestName,
      PipelineError error,
      PipelineContext context,
      CancellationToken ct);
}
