namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Optional transport capability exposing HTTP method and target origin metadata for cookie-authenticated CSRF validation.
/// </summary>
public interface IHttpRequestMetadata
{
   /// <summary>HTTP request method (for example, <c>"GET"</c>, <c>"POST"</c>, <c>"PUT"</c>, <c>"DELETE"</c>).</summary>
   public string HttpMethod { get; }

   /// <summary>Target request scheme (<c>"http"</c> or <c>"https"</c>) when known.</summary>
   public string? Scheme { get; }

   /// <summary>Target request host (including optional port) when known.</summary>
   public string? Host { get; }
}
