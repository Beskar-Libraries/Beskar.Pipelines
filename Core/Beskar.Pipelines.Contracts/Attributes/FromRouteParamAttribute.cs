namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Binds a request parameter or property on demand from an HTTP route segment (for example, <c>/orders/{id}</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class FromRouteParamAttribute(string? name = null) : Attribute
{
   /// <summary>Explicit route token name, or <see langword="null"/> to match the parameter name.</summary>
   public string? Name { get; } = name;
}
