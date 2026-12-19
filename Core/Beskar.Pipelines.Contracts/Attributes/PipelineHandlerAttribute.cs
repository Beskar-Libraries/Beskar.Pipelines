using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Controls the DI service lifetime used by the source generator when registering a pipeline handler.
/// Stateless handlers marked <see cref="ServiceLifetime.Singleton"/> are injected directly into compiled pipelines with zero per-call DI lookups.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class PipelineHandlerAttribute(ServiceLifetime lifetime) : Attribute
{
   /// <summary>Target DI lifetime (<see cref="ServiceLifetime.Scoped"/>, <see cref="ServiceLifetime.Singleton"/>, or <see cref="ServiceLifetime.Transient"/>).</summary>
   public ServiceLifetime Lifetime { get; } = lifetime;
}
