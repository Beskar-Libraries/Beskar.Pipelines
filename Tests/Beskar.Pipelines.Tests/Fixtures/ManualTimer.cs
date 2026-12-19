namespace Beskar.Pipelines.Tests.Fixtures;

internal sealed class ManualTimer : ITimer
{
   private readonly ManualTimeProvider _owner;
   private readonly TimerCallback _callback;
   private readonly object? _state;

   public ManualTimer(
      ManualTimeProvider owner,
      TimerCallback callback,
      object? state,
      TimeSpan dueTime,
      TimeSpan period)
   {
      _owner = owner;
      _callback = callback;
      _state = state;
      Period = period;
      Change(dueTime, period);
   }

   public long? DueAtTicks { get; private set; }

   public TimeSpan Period { get; private set; }

   public bool IsDisposed { get; private set; }

   public bool Change(TimeSpan dueTime, TimeSpan period)
   {
      if (IsDisposed)
      {
         return false;
      }

      Period = period;
      DueAtTicks = dueTime == Timeout.InfiniteTimeSpan
         ? null
         : _owner.GetTimestamp() + Math.Max(0L, dueTime.Ticks);

      return true;
   }

   public void Fire(long nowTicks)
   {
      if (IsDisposed)
      {
         return;
      }

      DueAtTicks = Period == Timeout.InfiniteTimeSpan || Period <= TimeSpan.Zero
         ? null
         : nowTicks + Period.Ticks;

      _callback(_state);
   }

   public void Dispose()
   {
      IsDisposed = true;
      DueAtTicks = null;
   }

   public ValueTask DisposeAsync()
   {
      Dispose();
      return ValueTask.CompletedTask;
   }
}
