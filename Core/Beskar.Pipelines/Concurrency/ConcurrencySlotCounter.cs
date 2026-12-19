namespace Beskar.Pipelines.Concurrency;

internal sealed class ConcurrencySlotCounter
{
   private int _active;

   public bool TryEnter(int maxConcurrent)
   {
      while (true)
      {
         var current = Volatile.Read(ref _active);

         if (current >= maxConcurrent)
         {
            return false;
         }

         if (Interlocked.CompareExchange(ref _active, current + 1, current) == current)
         {
            return true;
         }
      }
   }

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
