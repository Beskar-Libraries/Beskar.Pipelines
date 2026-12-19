using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Registers an open-generic <c>IPipelineStage&lt;TRequest, TResponse&gt;</c> for compile-time struct pipeline wiring.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class PipelineStageAttribute(int order) : Attribute
{
   /// <summary>Execution order; smaller numbers execute earlier (closer to the outer transport edge).</summary>
   public int Order { get; } = order;

   /// <summary>DI service lifetime for this stage. Defaults to <see cref="ServiceLifetime.Singleton"/> for zero per-call DI lookups; use <see cref="ServiceLifetime.Scoped"/> when injecting per-request services such as an EF Core <c>DbContext</c>.</summary>
   public ServiceLifetime Lifetime { get; init; } = ServiceLifetime.Singleton;

   /// <summary>Optional marker attribute type required on a request for this stage to be wired into its generated pipeline.</summary>
   public Type? RequiresAttribute { get; init; }

   /// <summary>Optional interface type required on a request (for example, <c>typeof(IValidatable)</c>) for this stage to be wired.</summary>
   public Type? RequiresInterface { get; init; }

   /// <summary>When <see langword="true"/>, this stage is wired automatically only for requests whose response implements <c>IPipelineFailureFactory&lt;T&gt;</c> without reporting diagnostics for plain responses.</summary>
   public bool OnlyWhenFailureFactory { get; init; }

   /// <summary>Optional pipeline names (from <see cref="PipelineAttribute"/>) this stage applies to. Empty means all pipelines unless excluded.</summary>
   public string[] Pipelines { get; init; } = [];

   /// <summary>Optional pipeline names excluded from running this stage.</summary>
   public string[] ExcludedPipelines { get; init; } = [];

   /// <summary>When <see langword="true"/>, requests decorated with <see cref="AllowAnonymousAttribute"/> omit this stage at compile time.</summary>
   public bool HonorAllowAnonymous { get; init; }
}
