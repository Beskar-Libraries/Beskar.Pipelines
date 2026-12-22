using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Transports;

/// <summary>
/// WebSocket envelope transport implementing metadata, <see cref="IStreamPushTransport"/>, and optional duplex <see cref="PipeReader"/>/<see cref="PipeWriter"/> streaming without post-upgrade cookies.
/// </summary>
public sealed class WebSocketTransportContext : ITransportContext, IStreamPushTransport, IInputPipeTransport, IOutputPipeTransport
{
   private readonly Lock _responseLock = new();
   private readonly Dictionary<string, string> _requestHeaders = new(StringComparer.OrdinalIgnoreCase);
   private readonly Dictionary<string, string> _responseHeaders = new(StringComparer.OrdinalIgnoreCase);
   private readonly List<PushedFrame> _pushedFrames = [];

   private readonly Func<string, ReadOnlyMemory<byte>, CancellationToken, ValueTask>? _pushCallback;
   private readonly bool _recordPushedFrames;

   private PipeReader? _inputPipe;
   private PipeWriter? _outputPipe;

   /// <summary>Initializes a new <see cref="WebSocketTransportContext"/>.</summary>
   public WebSocketTransportContext(
      string? remoteAddress = null,
      string correlationId = "",
      Func<string, ReadOnlyMemory<byte>, CancellationToken, ValueTask>? pushCallback = null,
      bool? recordPushedFrames = null)
   {
      RemoteAddress = remoteAddress;
      CorrelationId = correlationId;
      _pushCallback = pushCallback;
      _recordPushedFrames = recordPushedFrames ?? (pushCallback is null);
   }

   /// <inheritdoc />
   public string TransportName => "websocket";

   /// <inheritdoc />
   public string CorrelationId { get; set; }

   /// <inheritdoc />
   public string? RemoteAddress { get; set; }

   /// <inheritdoc />
   public PipeReader InputPipe => _inputPipe
      ?? throw new InvalidOperationException("No input pipe has been attached to this WebSocketTransportContext.");

   /// <inheritdoc />
   public long? ContentLength { get; set; }

   /// <inheritdoc />
   public string? ContentType { get; set; }

   /// <inheritdoc />
   public PipeWriter OutputPipe => _outputPipe
      ?? throw new InvalidOperationException("No output pipe has been attached to this WebSocketTransportContext.");

   /// <summary>Outgoing content type set via <see cref="SetContentType"/>.</summary>
   public string? ResponseContentType { get; private set; }

   /// <summary>Outgoing envelope headers emitted by pipeline stages and handlers.</summary>
   public IReadOnlyDictionary<string, string> ResponseHeaders => _responseHeaders;

   /// <summary>Frames pushed over this WebSocket session.</summary>
   public IReadOnlyList<PushedFrame> PushedFrames => _pushedFrames;

   /// <summary>Attaches a <see cref="PipeReader"/> carrying incoming WebSocket binary or text message frames.</summary>
   public WebSocketTransportContext WithInputPipe(PipeReader reader, string? contentType = null, long? contentLength = null)
   {
      ArgumentNullException.ThrowIfNull(reader);

      _inputPipe = reader;
      ContentType = contentType;
      ContentLength = contentLength;
      return this;
   }

   /// <summary>Attaches a <see cref="PipeWriter"/> forwarding outgoing stream bytes over WebSocket frames.</summary>
   public WebSocketTransportContext WithOutputPipe(PipeWriter writer)
   {
      ArgumentNullException.ThrowIfNull(writer);

      _outputPipe = writer;
      return this;
   }

   /// <inheritdoc />
   public void SetContentType(string contentType)
   {
      lock (_responseLock)
      {
         ResponseContentType = contentType;
         _responseHeaders["Content-Type"] = contentType;
      }
   }

   /// <summary>Sets an incoming envelope header before dispatch.</summary>
   public WebSocketTransportContext WithHeader(string key, string value)
   {
      _requestHeaders[key] = value;
      return this;
   }

   /// <summary>Clears headers, pushed frames, and pipe references so this transport can be reused safely.</summary>
   public void Reset(string? remoteAddress = null, string correlationId = "")
   {
      lock (_responseLock)
      {
         _requestHeaders.Clear();
         _responseHeaders.Clear();
         _pushedFrames.Clear();
      }

      _inputPipe = null;
      _outputPipe = null;
      ContentLength = null;
      ContentType = null;
      ResponseContentType = null;

      RemoteAddress = remoteAddress;
      CorrelationId = correlationId;
   }

   /// <inheritdoc />
   public bool TryGetMetadata(string key, [NotNullWhen(true)] out string? value)
      => _requestHeaders.TryGetValue(key, out value);

   /// <inheritdoc />
   public void SetResponseMetadata(string key, string value)
   {
      lock (_responseLock)
      {
         _responseHeaders[key] = value;
      }
   }

   /// <inheritdoc />
   public bool TryGetFeature<TFeature>([NotNullWhen(true)] out TFeature? feature)
      where TFeature : class
   {
      if (typeof(TFeature) == typeof(IInputPipeTransport) && _inputPipe is null)
      {
         feature = null;
         return false;
      }

      if (typeof(TFeature) == typeof(IOutputPipeTransport) && _outputPipe is null)
      {
         feature = null;
         return false;
      }

      if (this is TFeature matched)
      {
         feature = matched;
         return true;
      }

      feature = null;
      return false;
   }

   /// <inheritdoc />
   public ValueTask PushAsync(string eventName, ReadOnlyMemory<byte> payload, CancellationToken ct = default)
   {
      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromCanceled(ct);
      }

      if (_recordPushedFrames)
      {
         var copy = payload.ToArray();

         lock (_responseLock)
         {
            _pushedFrames.Add(new PushedFrame(eventName, copy));
         }
      }

      return _pushCallback is not null
         ? _pushCallback(eventName, payload, ct)
         : ValueTask.CompletedTask;
   }
}
