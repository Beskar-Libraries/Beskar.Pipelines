namespace Beskar.Pipelines.Transports;

/// <summary>
/// Frame recorded by an <c>IStreamPushTransport</c> implementation.
/// </summary>
public readonly record struct PushedFrame(string EventName, ReadOnlyMemory<byte> Payload);
