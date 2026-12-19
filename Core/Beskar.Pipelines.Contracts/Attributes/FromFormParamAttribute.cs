namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Binds a request property or primary constructor parameter from an HTTP form field (<c>application/x-www-form-urlencoded</c> or <c>multipart/form-data</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class FromFormParamAttribute(string? name = null) : Attribute
{
   /// <summary>Optional form field name override. Defaults to the C# parameter or property name.</summary>
   public string? Name { get; } = name;
}
