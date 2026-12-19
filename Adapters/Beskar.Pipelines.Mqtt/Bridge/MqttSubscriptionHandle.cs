namespace Beskar.Pipelines.Mqtt.Bridge;

internal sealed class MqttSubscriptionHandle(
   IAsyncDisposable inner,
   Action<MqttSubscriptionHandle> onDisposed)
   : IAsyncDisposable
{
   private readonly IAsyncDisposable _inner = inner;
   private readonly Action<MqttSubscriptionHandle> _onDisposed = onDisposed;

   private int _disposed;

   public async ValueTask DisposeAsync()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      _onDisposed(this);
      await _inner.DisposeAsync().ConfigureAwait(false);
   }
}
