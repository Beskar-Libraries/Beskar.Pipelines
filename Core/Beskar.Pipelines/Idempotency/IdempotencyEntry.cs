namespace Beskar.Pipelines.Idempotency;

internal sealed class IdempotencyEntry
{
   public long LeaseToken { get; init; }

   public string? RequestFingerprint { get; init; }

   public bool IsCompleted { get; set; }

   public long ExpiresAtUnixSeconds { get; set; }

   public object? CachedResponse { get; set; }
}
