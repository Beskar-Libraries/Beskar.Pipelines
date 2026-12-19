namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Excludes a specific <c>IPipelineStage&lt;,&gt;</c> from being compiled into the decorated request's generated pipeline.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class SkipPipelineStageAttribute(Type stageType) : Attribute
{
   /// <summary>Open-generic stage type to skip (for example, <c>typeof(LanguageResolutionStage&lt;,&gt;)</c>).</summary>
   public Type StageType { get; } = stageType;
}
