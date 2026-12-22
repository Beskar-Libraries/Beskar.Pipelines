namespace Beskar.Pipelines.RateLimiting;

internal sealed class FixedWindowBucket
{
   private readonly Lock _lock = new();

   private long _windowStartTicks = long.MinValue;
   private long _windowTicks;
   private int _permits;
   private int _count;
   private bool _removed;

   public bool TryMarkRemovedIfExpired(long nowTicks, out long expiresAtTicks)
   {
      lock (_lock)
      {
         if (_removed || _windowStartTicks == long.MinValue)
         {
            expiresAtTicks = long.MaxValue;
            return false;
         }

         if (nowTicks < _windowStartTicks || (nowTicks - _windowStartTicks) >= _windowTicks)
         {
            _removed = true;
            expiresAtTicks = 0;
            return true;
         }

         expiresAtTicks = _windowStartTicks > DateTimeOffset.MaxValue.UtcTicks - _windowTicks
            ? DateTimeOffset.MaxValue.UtcTicks
            : _windowStartTicks + _windowTicks;
         return false;
      }
   }

   public bool TryMarkRemovedIfNotExhausted(long nowTicks)
   {
      lock (_lock)
      {
         if (_removed)
         {
            return false;
         }

         var isExhausted = _windowStartTicks != long.MinValue
            && nowTicks >= _windowStartTicks
            && (nowTicks - _windowStartTicks) < _windowTicks
            && _count >= _permits;

         if (isExhausted)
         {
            return false;
         }

         _removed = true;
         return true;
      }
   }

   public bool TryForceMarkRemoved()
   {
      lock (_lock)
      {
         if (_removed)
         {
            return false;
         }

         _removed = true;
         return true;
      }
   }

   public bool TryAcquire(
      long nowTicks,
      int permits,
      int windowSeconds,
      out bool wasRemoved,
      out int remaining,
      out int retryAfterSeconds)
   {
      var windowTicks = (long)windowSeconds * TimeSpan.TicksPerSecond;

      lock (_lock)
      {
         if (_removed)
         {
            wasRemoved = true;
            remaining = 0;
            retryAfterSeconds = 0;
            return false;
         }

         wasRemoved = false;

         if (_windowStartTicks == long.MinValue
            || nowTicks < _windowStartTicks
            || (nowTicks - _windowStartTicks) >= windowTicks)
         {
            _windowStartTicks = nowTicks;
            _windowTicks = windowTicks;
            _count = 0;
         }
         else
         {
            _windowTicks = windowTicks;
         }

         _permits = permits;

         if (_count < permits)
         {
            _count++;
            remaining = permits - _count;
            retryAfterSeconds = 0;
            return true;
         }

         remaining = 0;
         var elapsedTicks = nowTicks - _windowStartTicks;
         var remainingTicks = windowTicks - elapsedTicks;
         var remainingSeconds = (remainingTicks + TimeSpan.TicksPerSecond - 1) / TimeSpan.TicksPerSecond;
         retryAfterSeconds = (int)Math.Clamp(remainingSeconds, 1L, windowSeconds);
         return false;
      }
   }
}
