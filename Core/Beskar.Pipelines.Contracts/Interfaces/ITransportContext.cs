using System.Diagnostics.CodeAnalysis;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Transport-agnostic request and response bridge implemented by ASP.NET Core, raw HTTP, WebSocket, MQTT, or in-memory adapters.
/// </summary>
public interface ITransportContext
{
   /// <summary>Identifier describing the underlying transport (for example, <c>"aspnet"</c>, <c>"websocket"</c>, or <c>"memory"</c>).</summary>
   public string TransportName { get; }

   /// <summary>Initial correlation identifier extracted from the transport, if any.</summary>
   public string CorrelationId { get; }

   /// <summary>Remote peer IP address or client identifier, if available.</summary>
   public string? RemoteAddress { get; }

   /// <summary>Reads incoming transport metadata (such as HTTP headers, MQTT v5 UserProperties, or WebSocket frame headers).</summary>
   public bool TryGetMetadata(string key, [NotNullWhen(true)] out string? value);

   /// <summary>Writes outgoing transport metadata (such as response headers or envelope properties).</summary>
   public void SetResponseMetadata(string key, string value);

   /// <summary>Resolves an optional transport capability interface (such as <see cref="ICookieTransport"/>, <see cref="IInputPipeTransport"/>, <see cref="IOutputPipeTransport"/>, or <see cref="IStreamPushTransport"/>) without allocation.</summary>
   public bool TryGetFeature<TFeature>([NotNullWhen(true)] out TFeature? feature)
      where TFeature : class;
}
