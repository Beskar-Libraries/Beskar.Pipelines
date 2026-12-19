namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Binds a request parameter or property on demand from an incoming HTTP header or transport metadata key.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class FromHeaderParamAttribute(string name) : Attribute
{
   /// <summary>Header name to extract.</summary>
   public string Name { get; } = name;
}
