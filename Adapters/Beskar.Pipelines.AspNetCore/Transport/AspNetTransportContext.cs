using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Transports;
using Microsoft.AspNetCore.Http;

namespace Beskar.Pipelines.AspNetCore.Transport;

/// <summary>
/// Poolable, framework-agnostic <see cref="ITransportContext"/>, <see cref="ICookieTransport"/>, <see cref="IInputPipeTransport"/>,
/// and <see cref="IOutputPipeTransport"/> adapter over raw ASP.NET Core <see cref="HttpContext"/>.
/// Requires zero ASP.NET Core authentication, localization, or rate-limiting middleware.
/// </summary>
public sealed class AspNetTransportContext : ITransportContext, ICookieTransport, IInputPipeTransport, IOutputPipeTransport, IFormTransport, IHttpRequestMetadata
{
   private HttpContext? _http;
   private IFormCollection? _form;
   private FormFilePart[]? _formFiles;

   internal AspNetTransportContext()
   {
   }

   /// <summary>Initializes a new <see cref="AspNetTransportContext"/> wrapping <paramref name="httpContext"/>.</summary>
   public AspNetTransportContext(HttpContext httpContext)
   {
      Bind(httpContext);
   }

   private HttpContext Http => _http
      ?? throw new InvalidOperationException("AspNetTransportContext is not currently bound to an HttpContext.");

   /// <inheritdoc />
   public string TransportName => "aspnet";

   /// <inheritdoc />
   public string CorrelationId
   {
      get
      {
         var http = Http;
         return http.Request.Headers.TryGetValue("X-Correlation-Id", out var values) && values.Count > 0 && !string.IsNullOrWhiteSpace(values[0])
            ? values[0]!
            : http.TraceIdentifier;
      }
   }

   /// <inheritdoc />
   public string? RemoteAddress => Http.Connection.RemoteIpAddress?.ToString();

   /// <inheritdoc />
   public string HttpMethod => Http.Request.Method;

   /// <inheritdoc />
   public string? Scheme => Http.Request.Scheme;

   /// <inheritdoc />
   public string? Host => Http.Request.Host.HasValue ? Http.Request.Host.Value : null;

   /// <inheritdoc />
   public PipeReader InputPipe => Http.Request.BodyReader;

   /// <inheritdoc />
   public long? ContentLength => Http.Request.ContentLength;

   /// <inheritdoc />
   public string? ContentType => Http.Request.ContentType;

   /// <inheritdoc />
   public PipeWriter OutputPipe => Http.Response.BodyWriter;

   /// <inheritdoc />
   public IReadOnlyList<FormFilePart> Files
   {
      get
      {
         if (_form is null || _form.Files.Count == 0)
         {
            return [];
         }

         var cached = _formFiles;

         if (cached is not null)
         {
            return cached;
         }

         var count = _form.Files.Count;
         var parts = new FormFilePart[count];

         for (var i = 0; i < count; i++)
         {
            var file = _form.Files[i];
            parts[i] = new FormFilePart(
               file.Name,
               file.FileName,
               file.ContentType ?? "application/octet-stream",
               file.Length,
               file.OpenReadStream);
         }

         _formFiles = parts;
         return parts;
      }
   }

   /// <inheritdoc />
   public void SetContentType(string contentType)
   {
      var response = Http.Response;

      if (!response.HasStarted)
      {
         response.ContentType = contentType;
      }
   }

   /// <summary>Binds this pooled adapter to <paramref name="httpContext"/>.</summary>
   public void Bind(HttpContext httpContext)
   {
      ArgumentNullException.ThrowIfNull(httpContext);
      _http = httpContext;
      _form = null;
      _formFiles = null;
   }

   /// <summary>Attaches a parsed <see cref="IFormCollection"/> for <see cref="IFormTransport"/> access during this request.</summary>
   public void BindForm(IFormCollection form)
   {
      ArgumentNullException.ThrowIfNull(form);
      _form = form;
      _formFiles = null;
   }

   /// <summary>Clears the bound <see cref="HttpContext"/> and form references before returning to the pool.</summary>
   public void Reset()
   {
      _http = null;
      _form = null;
      _formFiles = null;
   }

   internal bool TryResetForPool()
   {
      if (Interlocked.Exchange(ref _http, null) is null)
      {
         return false;
      }

      _form = null;
      _formFiles = null;
      return true;
   }

   /// <inheritdoc />
   public bool TryGetMetadata(string key, [NotNullWhen(true)] out string? value)
   {
      if (Http.Request.Headers.TryGetValue(key, out var values) && values.Count > 0)
      {
         value = values.Count == 1 ? values[0] : values.ToString();
         return value is not null;
      }

      value = null;
      return false;
   }

   /// <inheritdoc />
   public void SetResponseMetadata(string key, string value)
   {
      var response = Http.Response;

      if (!response.HasStarted)
      {
         response.Headers[key] = value;
      }
   }

   /// <inheritdoc />
   public bool TryGetFeature<TFeature>([NotNullWhen(true)] out TFeature? feature)
      where TFeature : class
   {
      if (typeof(TFeature) == typeof(IFormTransport) && _form is null)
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
   public bool TryGetFormField(string name, [NotNullWhen(true)] out string? value)
   {
      if (_form is not null && _form.TryGetValue(name, out var values) && values.Count > 0)
      {
         value = values.Count == 1 ? values[0] : values.ToString();
         return value is not null;
      }

      value = null;
      return false;
   }

   /// <inheritdoc />
   public bool TryGetCookie(string name, [NotNullWhen(true)] out string? value)
      => Http.Request.Cookies.TryGetValue(name, out value);

   /// <inheritdoc />
   public void SetCookie(string name, string value, in CookieSpec spec = default)
   {
      var effectivePath = string.IsNullOrEmpty(spec.Path) ? "/" : spec.Path;
      RawHttpCookieFormatter.ValidateCookieSecurityConstraints(name, effectivePath, spec.Domain, spec.Secure, spec.SameSite, nameof(spec));

      var response = Http.Response;

      if (response.HasStarted)
      {
         return;
      }

      var options = new CookieOptions
      {
         Path = effectivePath,
         Domain = spec.Domain,
         HttpOnly = spec.HttpOnly,
         Secure = spec.Secure,
         SameSite = MapSameSite(spec.SameSite),
         MaxAge = spec.MaxAge
      };

      response.Cookies.Append(name, value, options);
   }

   /// <inheritdoc />
   public void DeleteCookie(string name, string path = "/", string? domain = null)
   {
      var response = Http.Response;

      if (response.HasStarted)
      {
         return;
      }

      var effectivePath = string.IsNullOrEmpty(path) ? "/" : path;
      var requiresSecure = name.StartsWith("__Host-", StringComparison.Ordinal)
         || name.StartsWith("__Secure-", StringComparison.Ordinal);

      var options = new CookieOptions
      {
         Path = effectivePath,
         Domain = domain,
         Secure = requiresSecure
      };

      response.Cookies.Delete(name, options);
   }

   /// <inheritdoc />
   public void DeleteCookie(string name, in CookieSpec spec)
   {
      var response = Http.Response;

      if (response.HasStarted)
      {
         return;
      }

      var effectivePath = string.IsNullOrEmpty(spec.Path) ? "/" : spec.Path;
      var requiresSecure = spec.Secure
         || name.StartsWith("__Host-", StringComparison.Ordinal)
         || name.StartsWith("__Secure-", StringComparison.Ordinal);

      var options = new CookieOptions
      {
         Path = effectivePath,
         Domain = spec.Domain,
         HttpOnly = spec.HttpOnly,
         Secure = requiresSecure,
         SameSite = MapSameSite(spec.SameSite)
      };

      response.Cookies.Delete(name, options);
   }

   private static SameSiteMode MapSameSite(CookieSameSite sameSite)
      => sameSite switch
      {
         CookieSameSite.None => SameSiteMode.None,
         CookieSameSite.Lax => SameSiteMode.Lax,
         CookieSameSite.Strict => SameSiteMode.Strict,
         _ => SameSiteMode.Unspecified
      };
}
