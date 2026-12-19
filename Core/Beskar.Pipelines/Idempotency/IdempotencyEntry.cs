namespace Beskar.Pipelines.Idempotency;

internal sealed class IdempotencyEntry
{
   public bool IsCompleted { get; set; }

   public long ExpiresAtUnixSeconds { get; set; }

   public object? CachedResponse { get; set; }
}
