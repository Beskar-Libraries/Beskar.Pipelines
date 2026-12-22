namespace Beskar.Pipelines.Idempotency;

internal sealed class IdempotencyEntry
{
   public long LeaseToken { get; init; }

   public string? RequestFingerprint { get; init; }

   public bool IsCompleted { get; set; }

   public bool IsRemoved { get; set; }

   public long ExpiresAtUtcTicks { get; set; }

   public object? CachedResponse { get; set; }
}
