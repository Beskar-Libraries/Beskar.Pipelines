namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Optional transport capability for pushing asynchronous frames or events (such as WebSockets, SSE, or MQTT replies).
/// </summary>
public interface IStreamPushTransport
{
   /// <summary>Pushes an event frame to the connected client or peer.</summary>
   public ValueTask PushAsync(string eventName, ReadOnlyMemory<byte> payload, CancellationToken ct = default);
}
