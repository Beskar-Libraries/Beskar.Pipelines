using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Transports;

/// <summary>
/// Poolable raw HTTP transport adapter with zero ASP.NET Core dependencies, RFC 6265 cookies, and optional zero-copy <see cref="PipeReader"/>/<see cref="PipeWriter"/> bodies.
/// </summary>
public sealed class RawHttpTransportContext : ITransportContext, ICookieTransport, IInputPipeTransport, IOutputPipeTransport, IHttpRequestMetadata
{
   private readonly Dictionary<string, string> _requestHeaders = new(StringComparer.OrdinalIgnoreCase);
   private readonly Dictionary<string, string> _responseHeaders = new(StringComparer.OrdinalIgnoreCase);
   private readonly List<string> _setCookieHeaders = [];

   private PipeReader? _inputPipe;
   private PipeWriter? _outputPipe;
   private string _httpMethod = string.Empty;

   /// <summary>Initializes a new <see cref="RawHttpTransportContext"/>.</summary>
   public RawHttpTransportContext(string? remoteAddress = null, string correlationId = "")
   {
      RemoteAddress = remoteAddress;
      CorrelationId = correlationId;
   }

   /// <inheritdoc />
   public string TransportName => "raw-http";

   /// <inheritdoc />
   public string CorrelationId { get; set; }

   /// <inheritdoc />
   public string? RemoteAddress { get; set; }

   /// <inheritdoc />
   public string HttpMethod
   {
      get => _httpMethod;
      set => _httpMethod = value ?? string.Empty;
   }

   /// <inheritdoc />
   public string? Scheme { get; set; }

   /// <inheritdoc />
   public string? Host { get; set; }

   /// <inheritdoc />
   public PipeReader InputPipe => _inputPipe
      ?? throw new InvalidOperationException("No input pipe has been attached to this RawHttpTransportContext.");

   /// <inheritdoc />
   public long? ContentLength { get; set; }

   /// <inheritdoc />
   public string? ContentType { get; set; }

   /// <inheritdoc />
   public PipeWriter OutputPipe => _outputPipe
      ?? throw new InvalidOperationException("No output pipe has been attached to this RawHttpTransportContext.");

   /// <summary>Outgoing content type set via <see cref="SetContentType"/>.</summary>
   public string? ResponseContentType { get; private set; }

   /// <summary>Response headers written during pipeline execution.</summary>
   public IReadOnlyDictionary<string, string> ResponseHeaders => _responseHeaders;

   /// <summary>Formatted RFC 6265 <c>Set-Cookie</c> headers emitted during pipeline execution.</summary>
   public IReadOnlyList<string> SetCookieHeaders => _setCookieHeaders;

   /// <summary>Attaches a zero-copy <see cref="PipeReader"/> representing the incoming raw HTTP body.</summary>
   public RawHttpTransportContext WithInputPipe(PipeReader reader, string? contentType = null, long? contentLength = null)
   {
      ArgumentNullException.ThrowIfNull(reader);

      _inputPipe = reader;
      ContentType = contentType;
      ContentLength = contentLength;
      return this;
   }

   /// <summary>Attaches a zero-copy <see cref="PipeWriter"/> for streaming response body bytes.</summary>
   public RawHttpTransportContext WithOutputPipe(PipeWriter writer)
   {
      ArgumentNullException.ThrowIfNull(writer);

      _outputPipe = writer;
      return this;
   }

   /// <inheritdoc />
   public void SetContentType(string contentType)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
      ValidateHeaderValue(contentType, nameof(contentType));

      ResponseContentType = contentType;
      _responseHeaders["Content-Type"] = contentType;
   }

   /// <summary>Configures HTTP method and target origin metadata for cookie CSRF validation.</summary>
   public RawHttpTransportContext WithRequestOrigin(string httpMethod, string? scheme = null, string? host = null)
   {
      _httpMethod = httpMethod ?? string.Empty;
      Scheme = scheme;
      Host = host;
      return this;
   }

   /// <summary>Adds or replaces an incoming HTTP request header before dispatch.</summary>
   public RawHttpTransportContext WithHeader(string name, string value)
   {
      _requestHeaders[name] = value;
      return this;
   }

   /// <summary>Appends an incoming HTTP header value, combining repeated <c>Cookie</c> headers with <c>"; "</c> and other headers with <c>", "</c>.</summary>
   public RawHttpTransportContext AppendHeader(string name, string value)
   {
      if (_requestHeaders.TryGetValue(name, out var existing) && !string.IsNullOrEmpty(existing))
      {
         var separator = string.Equals(name, "Cookie", StringComparison.OrdinalIgnoreCase) ? "; " : ", ";
         _requestHeaders[name] = string.Concat(existing, separator, value);
      }
      else
      {
         _requestHeaders[name] = value;
      }

      return this;
   }

   /// <summary>Clears all request, response, and pipe references so this transport instance can be safely pooled and reused.</summary>
   public void Reset(string? remoteAddress = null, string correlationId = "")
   {
      _requestHeaders.Clear();
      _responseHeaders.Clear();
      _setCookieHeaders.Clear();

      _inputPipe = null;
      _outputPipe = null;
      _httpMethod = string.Empty;
      Scheme = null;
      Host = null;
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
      ValidateHeaderName(key, nameof(key));
      ValidateHeaderValue(value, nameof(value));

      _responseHeaders[key] = value;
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

      if (typeof(TFeature) == typeof(IHttpRequestMetadata) && string.IsNullOrEmpty(_httpMethod))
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
   {
      if (_requestHeaders.TryGetValue("Cookie", out var cookieHeader) && !string.IsNullOrEmpty(cookieHeader))
      {
         return RawHttpCookieFormatter.TryFindCookie(cookieHeader.AsSpan(), name.AsSpan(), out value);
      }

      value = null;
      return false;
   }

   /// <inheritdoc />
   public void SetCookie(string name, string value, in CookieSpec spec = default)
      => _setCookieHeaders.Add(RawHttpCookieFormatter.FormatSetCookie(name, value, in spec));

   /// <inheritdoc />
   public void DeleteCookie(string name, string path = "/", string? domain = null)
      => _setCookieHeaders.Add(RawHttpCookieFormatter.FormatDeleteCookie(name, path, domain));

   /// <inheritdoc />
   public void DeleteCookie(string name, in CookieSpec spec)
      => _setCookieHeaders.Add(RawHttpCookieFormatter.FormatDeleteCookie(name, in spec));

   private static void ValidateHeaderName(string name, string paramName)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(name, paramName);

      if (name.AsSpan().ContainsAnyExcept(RawHttpCookieFormatter.AllowedNameChars))
      {
         throw new ArgumentException("HTTP header name contains invalid RFC 9110 token characters.", paramName);
      }
   }

   private static void ValidateHeaderValue(string value, string paramName)
   {
      ArgumentNullException.ThrowIfNull(value, paramName);

      var span = value.AsSpan();

      for (var i = 0; i < span.Length; i++)
      {
         var ch = span[i];

         if (ch != '\t' && ch is < '\x20' or > '\x7E')
         {
            throw new ArgumentException("HTTP header value contains forbidden control or non-ASCII characters.", paramName);
         }
      }
   }
}
