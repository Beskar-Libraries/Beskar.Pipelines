using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Allocation-free inspection contract allowing resilience, caching, idempotency, and audit stages to inspect failures without reflection.
/// </summary>
public interface IPipelineResultInspectable
{
   /// <summary>Returns <see langword="true"/> and populates <paramref name="error"/> when this response represents a failure.</summary>
   public bool TryGetError(out PipelineError error);
}
