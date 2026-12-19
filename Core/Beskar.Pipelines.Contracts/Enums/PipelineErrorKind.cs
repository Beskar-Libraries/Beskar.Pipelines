using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Pipelines.Contracts.Enums;

/// <summary>
/// Transport-neutral classification of pipeline failures mapped by adapters (for example, to HTTP status codes or RPC error codes).
/// </summary>
[FastEnum]
public enum PipelineErrorKind : byte
{
   /// <summary>Unhandled or internal server failure.</summary>
   Unexpected = 0,

   /// <summary>Invalid input or domain validation failure.</summary>
   Validation = 1,

   /// <summary>Caller is unauthenticated or presented an invalid or expired credential.</summary>
   Unauthorized = 2,

   /// <summary>Caller is authenticated but lacks required roles or scopes.</summary>
   Forbidden = 3,

   /// <summary>Requested entity or resource was not found.</summary>
   NotFound = 4,

   /// <summary>State conflict or duplicate operation.</summary>
   Conflict = 5,

   /// <summary>Caller exceeded the configured rate limit.</summary>
   RateLimited = 6,

   /// <summary>Downstream service, bulkhead, or feature is temporarily unavailable.</summary>
   Unavailable = 7
}
