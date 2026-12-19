namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Exports an open-generic <see cref="PipelineStageAttribute"/> stage from this assembly so downstream assemblies referencing it
/// automatically discover and wire the stage at compile time.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true, Inherited = false)]
public sealed class ExportPipelineStageAttribute(Type stageType) : Attribute
{
   /// <summary>Open-generic stage type (for example, <c>typeof(DbTransactionStage&lt;,&gt;)</c>).</summary>
   public Type StageType { get; } = stageType;
}
