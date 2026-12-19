namespace Beskar.Pipelines.Concurrency;

internal sealed class ConcurrencySlotCounter
{
   private int _active;

   public bool TryEnter(int maxConcurrent, out bool wasRemoved)
   {
      while (true)
      {
         var current = Volatile.Read(ref _active);

         if (current < 0)
         {
            wasRemoved = true;
            return false;
         }

         if (current >= maxConcurrent)
         {
            wasRemoved = false;
            return false;
         }

         if (Interlocked.CompareExchange(ref _active, current + 1, current) == current)
         {
            wasRemoved = false;
            return true;
         }
      }
   }

   public bool TryMarkRemovedIfIdle()
      => Interlocked.CompareExchange(ref _active, -1, 0) == 0;

   public void Exit()
   {
      while (true)
      {
         var current = Volatile.Read(ref _active);

         if (current <= 0)
         {
            return;
         }

         if (Interlocked.CompareExchange(ref _active, current - 1, current) == current)
         {
            return;
         }
      }
   }
}
