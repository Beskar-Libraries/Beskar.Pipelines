namespace Beskar.Pipelines.Mqtt.Tests.Fixtures;

public sealed class MqttTestClock : TimeProvider
{
   private DateTimeOffset _utcNow;

   public MqttTestClock(DateTimeOffset? startUtc = null)
   {
      _utcNow = startUtc ?? new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
   }

   public override DateTimeOffset GetUtcNow()
      => _utcNow;

   public void Advance(TimeSpan delta)
      => _utcNow = _utcNow.Add(delta);
}
