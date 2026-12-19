using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Pipelines.Audit.Enums;

/// <summary>
/// Execution outcome recorded by <see cref="Stages.AuditStage{TRequest, TResponse}"/>.
/// </summary>
[FastEnum]
public enum PipelineAuditOutcome : byte
{
   /// <summary>Handler completed without a pipeline error or exception.</summary>
   Succeeded = 0,

   /// <summary>Handler returned a failed <c>IPipelineResultInspectable</c> error result.</summary>
   Failed = 1,

   /// <summary>Handler threw an unhandled exception.</summary>
   Exception = 2
}
