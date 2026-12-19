namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Attaches a compile-time execution timeout to a command or query.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class PipelineTimeoutAttribute(int milliseconds) : Attribute
{
   /// <summary>Maximum permitted execution duration in milliseconds.</summary>
   public int Milliseconds { get; } = milliseconds;
}
