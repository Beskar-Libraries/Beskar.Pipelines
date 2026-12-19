namespace Beskar.Pipelines.RateLimiting;

internal sealed class FixedWindowBucket
{
   private readonly Lock _lock = new();

   private long _windowStartSeconds = long.MinValue;
   private int _windowSeconds;
   private int _permits;
   private int _count;
   private bool _removed;

   public bool TryMarkRemovedIfExpired(long nowSeconds)
   {
      lock (_lock)
      {
         if (_removed || _windowStartSeconds == long.MinValue)
         {
            return false;
         }

         if ((nowSeconds - _windowStartSeconds) >= _windowSeconds || nowSeconds < _windowStartSeconds)
         {
            _removed = true;
            return true;
         }

         return false;
      }
   }

   public bool TryMarkRemovedIfNotExhausted(long nowSeconds)
   {
      lock (_lock)
      {
         if (_removed)
         {
            return false;
         }

         var isExhausted = _windowStartSeconds != long.MinValue
            && nowSeconds >= _windowStartSeconds
            && (nowSeconds - _windowStartSeconds) < _windowSeconds
            && _count >= _permits;

         if (isExhausted)
         {
            return false;
         }

         _removed = true;
         return true;
      }
   }

   public bool TryAcquire(
      long nowSeconds,
      int permits,
      int windowSeconds,
      out bool wasRemoved,
      out int remaining,
      out int retryAfterSeconds)
   {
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

         if (_windowStartSeconds == long.MinValue
            || nowSeconds < _windowStartSeconds
            || (nowSeconds - _windowStartSeconds) >= windowSeconds)
         {
            _windowStartSeconds = nowSeconds;
            _windowSeconds = windowSeconds;
            _count = 0;
         }
         else
         {
            _windowSeconds = windowSeconds;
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
         var elapsed = nowSeconds - _windowStartSeconds;
         var remainingSeconds = windowSeconds - elapsed;
         retryAfterSeconds = (int)Math.Clamp(remainingSeconds, 1L, windowSeconds);
         return false;
      }
   }
}
