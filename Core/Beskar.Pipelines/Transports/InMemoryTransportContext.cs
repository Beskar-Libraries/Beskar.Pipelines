using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Transports;

/// <summary>
/// Reusable in-memory transport implementing metadata, cookies, stream push, and optional <see cref="PipeReader"/>/<see cref="PipeWriter"/> capabilities.
/// </summary>
public sealed class InMemoryTransportContext
   : ITransportContext, ICookieTransport, IStreamPushTransport, IInputPipeTransport, IOutputPipeTransport, IFormTransport
{
   private readonly Lock _responseLock = new();
   private readonly Dictionary<string, string> _requestMetadata = new(StringComparer.OrdinalIgnoreCase);
   private readonly Dictionary<string, string> _responseMetadata = new(StringComparer.OrdinalIgnoreCase);
   private readonly Dictionary<string, string> _requestCookies = new(StringComparer.Ordinal);
   private Dictionary<string, string>? _formFields;
   private List<FormFilePart>? _formFiles;

   private readonly List<RecordedCookie> _responseCookies = [];
   private readonly List<string> _deletedCookies = [];
   private readonly List<PushedFrame> _pushedFrames = [];

   private PipeReader? _inputPipe;
   private PipeWriter? _outputPipe;

   /// <summary>Initializes a new <see cref="InMemoryTransportContext"/>.</summary>
   public InMemoryTransportContext(
      string transportName = "memory",
      string? remoteAddress = "127.0.0.1",
      string correlationId = "")
   {
      TransportName = transportName;
      RemoteAddress = remoteAddress;
      CorrelationId = correlationId;
   }

   /// <inheritdoc />
   public string TransportName { get; }

   /// <inheritdoc />
   public string CorrelationId { get; set; }

   /// <inheritdoc />
   public string? RemoteAddress { get; set; }

   /// <inheritdoc />
   public PipeReader InputPipe => _inputPipe
      ?? throw new InvalidOperationException("No input pipe has been attached to this InMemoryTransportContext.");

   /// <inheritdoc />
   public long? ContentLength { get; set; }

   /// <inheritdoc />
   public string? ContentType { get; set; }

   /// <inheritdoc />
   public PipeWriter OutputPipe => _outputPipe
      ?? throw new InvalidOperationException("No output pipe has been attached to this InMemoryTransportContext.");

   /// <summary>Outgoing content type set via <see cref="SetContentType"/>.</summary>
   public string? ResponseContentType { get; private set; }

   /// <summary>Outgoing metadata written during execution.</summary>
   public IReadOnlyDictionary<string, string> ResponseMetadata => _responseMetadata;

   /// <summary>Outgoing cookies written via <see cref="ICookieTransport.SetCookie"/>.</summary>
   public IReadOnlyList<RecordedCookie> ResponseCookies => _responseCookies;

   /// <summary>Cookie names deleted via <see cref="ICookieTransport.DeleteCookie(string, string, string?)"/>.</summary>
   public IReadOnlyList<string> DeletedCookies => _deletedCookies;

   /// <summary>Frames pushed via <see cref="IStreamPushTransport.PushAsync"/>.</summary>
   public IReadOnlyList<PushedFrame> PushedFrames => _pushedFrames;

   /// <inheritdoc />
   public IReadOnlyList<FormFilePart> Files => (IReadOnlyList<FormFilePart>?)_formFiles ?? [];

   /// <summary>Attaches a <see cref="PipeReader"/> for incoming streaming payload tests.</summary>
   public InMemoryTransportContext WithInputPipe(PipeReader reader, string? contentType = null, long? contentLength = null)
   {
      ArgumentNullException.ThrowIfNull(reader);

      _inputPipe = reader;
      ContentType = contentType;
      ContentLength = contentLength;
      return this;
   }

   /// <summary>Attaches a <see cref="PipeWriter"/> for outgoing streaming payload tests.</summary>
   public InMemoryTransportContext WithOutputPipe(PipeWriter writer)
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
         _responseMetadata["Content-Type"] = contentType;
      }
   }

   /// <summary>Sets an incoming metadata or header value before dispatch.</summary>
   public InMemoryTransportContext WithMetadata(string key, string value)
   {
      _requestMetadata[key] = value;
      return this;
   }

   /// <summary>Sets an incoming cookie value before dispatch.</summary>
   public InMemoryTransportContext WithCookie(string name, string value)
   {
      _requestCookies[name] = value;
      return this;
   }

   /// <summary>Adds an incoming form field before dispatch.</summary>
   public InMemoryTransportContext WithFormField(string name, string value)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(name);

      _formFields ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      _formFields[name] = value;
      return this;
   }

   /// <summary>Attaches an uploaded <see cref="FormFilePart"/> before dispatch.</summary>
   public InMemoryTransportContext WithFormFile(FormFilePart file)
   {
      ArgumentNullException.ThrowIfNull(file);

      _formFiles ??= [];
      _formFiles.Add(file);
      return this;
   }

   /// <summary>Clears all recorded metadata, cookies, frames, and pipe references for clean reuse.</summary>
   public void Reset(string? remoteAddress = "127.0.0.1", string correlationId = "")
   {
      lock (_responseLock)
      {
         _requestMetadata.Clear();
         _responseMetadata.Clear();
         _requestCookies.Clear();
         _responseCookies.Clear();
         _deletedCookies.Clear();
         _pushedFrames.Clear();
         _formFields?.Clear();
         _formFiles?.Clear();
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
      => _requestMetadata.TryGetValue(key, out value);

   /// <inheritdoc />
   public void SetResponseMetadata(string key, string value)
   {
      lock (_responseLock)
      {
         _responseMetadata[key] = value;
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

      if (typeof(TFeature) == typeof(IFormTransport)
         && (_formFields is null || _formFields.Count == 0)
         && (_formFiles is null || _formFiles.Count == 0))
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
   public bool TryGetCookie(string name, [NotNullWhen(true)] out string? value)
      => _requestCookies.TryGetValue(name, out value);

   /// <inheritdoc />
   public bool TryGetFormField(string name, [NotNullWhen(true)] out string? value)
   {
      if (_formFields is not null && _formFields.TryGetValue(name, out value))
      {
         return true;
      }

      value = null;
      return false;
   }

   /// <inheritdoc />
   public void SetCookie(string name, string value, in CookieSpec spec = default)
   {
      lock (_responseLock)
      {
         _responseCookies.Add(new RecordedCookie(name, value, spec));
      }
   }

   /// <inheritdoc />
   public void DeleteCookie(string name, string path = "/", string? domain = null)
   {
      lock (_responseLock)
      {
         _deletedCookies.Add(name);
      }
   }

   /// <inheritdoc />
   public void DeleteCookie(string name, in CookieSpec spec)
   {
      lock (_responseLock)
      {
         _deletedCookies.Add(name);
      }
   }

   /// <inheritdoc />
   public ValueTask PushAsync(string eventName, ReadOnlyMemory<byte> payload, CancellationToken ct = default)
   {
      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromCanceled(ct);
      }

      var copy = payload.ToArray();

      lock (_responseLock)
      {
         _pushedFrames.Add(new PushedFrame(eventName, copy));
      }

      return ValueTask.CompletedTask;
   }
}
