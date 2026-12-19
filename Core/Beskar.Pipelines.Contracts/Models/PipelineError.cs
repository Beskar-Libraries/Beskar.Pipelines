using Beskar.Pipelines.Contracts.Enums;

namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Allocation-free, transport-agnostic error payload returned by pipeline stages and handlers.
/// </summary>
public readonly record struct PipelineError(
   PipelineErrorKind Kind,
   string Code,
   string Message,
   int? RetryAfterSeconds = null)
{
   /// <summary>Creates a validation failure.</summary>
   public static PipelineError Validation(string code, string message)
      => new(PipelineErrorKind.Validation, code, message);

   /// <summary>Creates an unauthenticated failure.</summary>
   public static PipelineError Unauthorized(string code, string message)
      => new(PipelineErrorKind.Unauthorized, code, message);

   /// <summary>Creates an authorization failure.</summary>
   public static PipelineError Forbidden(string code, string message)
      => new(PipelineErrorKind.Forbidden, code, message);

   /// <summary>Creates a not-found failure.</summary>
   public static PipelineError NotFound(string code, string message)
      => new(PipelineErrorKind.NotFound, code, message);

   /// <summary>Creates a conflict failure.</summary>
   public static PipelineError Conflict(string code, string message)
      => new(PipelineErrorKind.Conflict, code, message);

   /// <summary>Creates a rate-limit failure with a retry-after window in seconds.</summary>
   public static PipelineError RateLimited(string code, string message, int retryAfterSeconds)
      => new(PipelineErrorKind.RateLimited, code, message, retryAfterSeconds);

   /// <summary>Creates an unavailable failure with an optional retry-after hint in seconds.</summary>
   public static PipelineError Unavailable(string code, string message, int? retryAfterSeconds = null)
      => new(PipelineErrorKind.Unavailable, code, message, retryAfterSeconds);

   /// <summary>Creates an unexpected failure.</summary>
   public static PipelineError Unexpected(string code, string message)
      => new(PipelineErrorKind.Unexpected, code, message);
}
