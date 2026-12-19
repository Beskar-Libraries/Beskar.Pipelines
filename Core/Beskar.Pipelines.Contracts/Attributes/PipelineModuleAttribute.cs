namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Overrides the module prefix used by the source generator for public <c>Add&lt;Name&gt;PipelineHandlers()</c>,
/// <c>Map&lt;Name&gt;PipelineEndpoints()</c>, and <c>&lt;Name&gt;PipelineDispatcherExtensions</c> declarations.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
public sealed class PipelineModuleAttribute : Attribute
{
   /// <summary>Initializes a <see cref="PipelineModuleAttribute"/> with a custom module <paramref name="name"/>.</summary>
   public PipelineModuleAttribute(string name)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(name);

      Name = name;
   }

   /// <summary>Custom module name prefix sanitized into a PascalCase C# identifier (for example, <c>"Orders"</c>).</summary>
   public string Name { get; }
}
