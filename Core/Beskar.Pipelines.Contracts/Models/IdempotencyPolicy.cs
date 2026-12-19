namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Immutable compile-time idempotency policy attached to requests decorated with <c>[Idempotent]</c>.
/// </summary>
public sealed class IdempotencyPolicy(string scopePrefix, int ttlSeconds, bool requireKey = false, bool validatePayload = false)
{
   /// <summary>Prefix isolating idempotency keys per request type.</summary>
   public string ScopePrefix { get; } = scopePrefix;

   /// <summary>Retention TTL in seconds for completed responses (clamped to at least 1).</summary>
   public int TtlSeconds { get; } = Math.Max(1, ttlSeconds);

   /// <summary>Whether missing <c>Idempotency-Key</c> metadata fails validation.</summary>
   public bool RequireKey { get; } = requireKey;

   /// <summary>Whether request payload fingerprints must match when replaying an idempotency key.</summary>
   public bool ValidatePayload { get; } = validatePayload;
}
