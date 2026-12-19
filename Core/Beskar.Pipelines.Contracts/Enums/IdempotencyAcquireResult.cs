using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Pipelines.Contracts.Enums;

/// <summary>
/// Outcome of attempting to acquire an idempotency slot.
/// </summary>
[FastEnum]
public enum IdempotencyAcquireResult : byte
{
   /// <summary>Caller acquired exclusive execution ownership for this key.</summary>
   Acquired = 0,

   /// <summary>A completed response already exists and was returned for replay.</summary>
   Replayed = 1,

   /// <summary>Another request with the exact same key is currently executing.</summary>
   InProgress = 2,

   /// <summary>The idempotency key was previously used with a different request payload.</summary>
   PayloadMismatch = 3
}
