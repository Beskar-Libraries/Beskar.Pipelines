namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Binds a request parameter or property on demand from an incoming cookie via <c>ICookieTransport</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class FromCookieParamAttribute(string name) : Attribute
{
   /// <summary>Cookie name to extract.</summary>
   public string Name { get; } = name;
}
