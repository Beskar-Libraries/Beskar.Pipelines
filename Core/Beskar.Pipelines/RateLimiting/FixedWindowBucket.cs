namespace Beskar.Pipelines.RateLimiting;

internal sealed class FixedWindowBucket
{
   private readonly Lock _lock = new();

   private long _windowStartSeconds = long.MinValue;
   private int _windowSeconds;
   private int _permits;
   private int _count;

   public bool IsExpired(long nowSeconds)
   {
      lock (_lock)
      {
         return _windowStartSeconds != long.MinValue && (nowSeconds - _windowStartSeconds) >= _windowSeconds;
      }
   }

   public bool IsExhausted(long nowSeconds)
   {
      lock (_lock)
      {
         return _windowStartSeconds != long.MinValue
            && (nowSeconds - _windowStartSeconds) < _windowSeconds
            && _count >= _permits;
      }
   }

   public bool TryAcquire(
      long nowSeconds,
      int permits,
      int windowSeconds,
      out int remaining,
      out int retryAfterSeconds)
   {
      lock (_lock)
      {
         if (_windowStartSeconds == long.MinValue || (nowSeconds - _windowStartSeconds) >= windowSeconds)
         {
            _windowStartSeconds = nowSeconds;
            _windowSeconds = windowSeconds;
            _count = 0;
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
         retryAfterSeconds = (int)Math.Max(1, windowSeconds - elapsed);
         return false;
      }
   }
}
