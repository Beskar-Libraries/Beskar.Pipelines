namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class ManualTimeProvider : TimeProvider
{
   private readonly Lock _lock = new();
   private readonly List<ManualTimer> _timers = [];
   private DateTimeOffset _utcNow;
   private long _ticks;

   public ManualTimeProvider(DateTimeOffset? startUtc = null)
   {
      _utcNow = startUtc ?? new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
      _ticks = _utcNow.UtcTicks;
   }

   public override long TimestampFrequency => TimeSpan.TicksPerSecond;

   public override DateTimeOffset GetUtcNow()
      => _utcNow;

   public override long GetTimestamp()
      => Volatile.Read(ref _ticks);

   public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
   {
      var timer = new ManualTimer(this, callback, state, dueTime, period);

      lock (_lock)
      {
         _timers.Add(timer);
      }

      if (dueTime == TimeSpan.Zero)
      {
         timer.Fire(GetTimestamp());
      }

      return timer;
   }

   public void Advance(TimeSpan delta)
   {
      long now;

      lock (_lock)
      {
         _utcNow = _utcNow.Add(delta);
         now = Interlocked.Add(ref _ticks, delta.Ticks);
      }

      FireDueTimers(now);
   }

   private void FireDueTimers(long nowTicks)
   {
      while (true)
      {
         List<ManualTimer>? due = null;

         lock (_lock)
         {
            for (var i = _timers.Count - 1; i >= 0; i--)
            {
               var t = _timers[i];

               if (t.IsDisposed)
               {
                  _timers.RemoveAt(i);
                  continue;
               }

               if (t.DueAtTicks is { } dueAt && dueAt <= nowTicks)
               {
                  due ??= [];
                  due.Add(t);
               }
            }
         }

         if (due is null || due.Count == 0)
         {
            return;
         }

         for (var i = 0; i < due.Count; i++)
         {
            due[i].Fire(nowTicks);
         }
      }
   }
}
