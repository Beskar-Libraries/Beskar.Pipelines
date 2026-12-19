namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Marks a command for automatic idempotent deduplication using the incoming <c>Idempotency-Key</c> metadata or header.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class IdempotentAttribute(int ttlSeconds = 300) : Attribute
{
   /// <summary>Duration in seconds to retain completed responses for replay.</summary>
   public int TtlSeconds { get; } = ttlSeconds;

   /// <summary>Whether requests lacking an <c>Idempotency-Key</c> header should be rejected with a validation error.</summary>
   public bool RequireKey { get; init; }

   /// <summary>Whether the request payload fingerprint must match on replay (always enabled automatically when the request implements <c>ICacheKeyable</c>).</summary>
   public bool ValidatePayload { get; init; }
}
