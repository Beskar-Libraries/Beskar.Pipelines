namespace Beskar.Pipelines.AspNetCore.Http;

/// <summary>
/// AOT-serializable HTTP error payload mapped from <c>PipelineError</c>.
/// </summary>
public readonly record struct PipelineErrorResponse(
   string Code,
   string Message,
   string Kind,
   int Status,
   string? CorrelationId,
   int? RetryAfterSeconds);
