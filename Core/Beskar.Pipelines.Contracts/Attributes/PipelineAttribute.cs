namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Assigns a command or query to a named compile-time pipeline profile (for example, <c>"api"</c>, <c>"webhook"</c>, or <c>"public"</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class PipelineAttribute(string name) : Attribute
{
   /// <summary>Logical pipeline profile name.</summary>
   public string Name { get; } = name;
}
