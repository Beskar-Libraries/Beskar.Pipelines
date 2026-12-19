namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Binds a request parameter or property on demand from an HTTP query-string parameter (for example, <c>?page=2</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class FromQueryParamAttribute(string? name = null) : Attribute
{
   /// <summary>Explicit query key name, or <see langword="null"/> to match the parameter name.</summary>
   public string? Name { get; } = name;
}
