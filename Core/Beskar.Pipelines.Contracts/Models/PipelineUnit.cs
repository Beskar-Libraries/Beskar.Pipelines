namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Zero-size marker value for commands that succeed without returning a payload.
/// </summary>
public readonly record struct PipelineUnit
{
   /// <summary>Shared unit value.</summary>
   public static PipelineUnit Value => default;

   /// <summary>Pre-built successful <see cref="PipelineResult{T}"/> containing <see cref="Value"/>.</summary>
   public static PipelineResult<PipelineUnit> Ok => PipelineResult<PipelineUnit>.Ok(Value);
}
