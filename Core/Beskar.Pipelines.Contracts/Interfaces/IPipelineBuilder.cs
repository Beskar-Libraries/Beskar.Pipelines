using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Fluent builder for configuring <c>Beskar.Pipelines</c> stages, adapters, stores, and generated handlers.
/// </summary>
public interface IPipelineBuilder
{
   /// <summary>Underlying service collection receiving pipeline registrations.</summary>
   public IServiceCollection Services { get; }
}
