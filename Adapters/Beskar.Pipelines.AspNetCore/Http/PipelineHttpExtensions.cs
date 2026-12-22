using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Beskar.Pipelines.AspNetCore.Transport;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.Observability;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.AspNetCore.Http;

/// <summary>
/// Minimal HTTP edge extensions adapting <see cref="HttpContext"/> to <c>Beskar.Pipelines</c> without ASP.NET Core auth or middleware pipelines.
/// </summary>
public static class PipelineHttpExtensions
{
   private static ReadOnlySpan<byte> SseEventPrefix => "event: "u8;
   private static ReadOnlySpan<byte> SseDataPrefix => "\ndata: "u8;
   private static ReadOnlySpan<byte> SseTerminator => "\n\n"u8;

   extension(HttpContext http)
   {
      /// <summary>Wraps <paramref name="http"/> in an <see cref="AspNetTransportContext"/>.</summary>
      public AspNetTransportContext ToPipelineTransport()
         => new(http);

      /// <summary>Rents a pooled <see cref="AspNetTransportContext"/> bound to <paramref name="http"/> with zero wrapper allocation.</summary>
      public AspNetTransportLease RentPipelineTransport(AspNetTransportPool? pool = null)
         => (pool ?? AspNetTransportPool.Shared).Rent(http);

      /// <summary>Writes a typed <see cref="PipelineResult{T}"/> directly as reflection-free JSON with mapped HTTP status codes.</summary>
      public async Task WritePipelineResultAsync<T>(
         PipelineResult<T> result,
         JsonTypeInfo<T> jsonTypeInfo,
         int successStatusCode = StatusCodes.Status200OK,
         CancellationToken ct = default)
      {
         ArgumentNullException.ThrowIfNull(http);
         ArgumentNullException.ThrowIfNull(jsonTypeInfo);

         if (http.Response.HasStarted)
         {
            return;
         }

         if (result.IsSuccess)
         {
            http.Response.StatusCode = successStatusCode;

            if (successStatusCode is StatusCodes.Status204NoContent or StatusCodes.Status205ResetContent or StatusCodes.Status304NotModified)
            {
               return;
            }

            http.Response.ContentType = "application/json; charset=utf-8";
            await JsonSerializer.SerializeAsync(http.Response.Body, result.Value, jsonTypeInfo, ct).ConfigureAwait(false);
            return;
         }

         await http.WritePipelineErrorAsync(result.Error, ct).ConfigureAwait(false);
      }

      /// <summary>Writes a void <see cref="PipelineResult{T}"/> (<see cref="PipelineUnit"/>) with no body on success or a mapped error response on failure.</summary>
      public Task WritePipelineUnitResultAsync(
         PipelineResult<PipelineUnit> result,
         int successStatusCode = StatusCodes.Status204NoContent,
         CancellationToken ct = default)
      {
         ArgumentNullException.ThrowIfNull(http);

         if (http.Response.HasStarted)
         {
            return Task.CompletedTask;
         }

         if (result.IsSuccess)
         {
            http.Response.StatusCode = successStatusCode;
            return Task.CompletedTask;
         }

         return http.WritePipelineErrorAsync(result.Error, ct);
      }

      /// <summary>Writes a localized <see cref="PipelineError"/> as a reflection-free JSON payload.</summary>
      public async Task WritePipelineErrorAsync(PipelineError error, CancellationToken ct = default)
      {
         ArgumentNullException.ThrowIfNull(http);

         if (http.Response.HasStarted)
         {
            return;
         }

         var status = MapStatusCode(error.Kind);
         var correlationId = http.Response.Headers.TryGetValue("X-Correlation-Id", out var corr) && corr.Count > 0
            ? corr[0]
            : http.TraceIdentifier;

         var payload = new PipelineErrorResponse(
            error.Code,
            error.Message,
            error.Kind.ToFastString(),
            status,
            correlationId,
            error.RetryAfterSeconds);

         http.Response.StatusCode = status;
         http.Response.ContentType = "application/json; charset=utf-8";

         if (error.RetryAfterSeconds is > 0
            && status is StatusCodes.Status429TooManyRequests or StatusCodes.Status503ServiceUnavailable
            && !http.Response.Headers.ContainsKey("Retry-After"))
         {
            http.Response.Headers.RetryAfter = error.RetryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture);
         }

         await JsonSerializer.SerializeAsync(
            http.Response.Body,
            payload,
            PipelineAspNetJsonContext.Default.PipelineErrorResponse,
            ct).ConfigureAwait(false);
      }

      /// <summary>Streams an <see cref="IAsyncEnumerable{T}"/> directly over <c>Response.BodyWriter</c> as reflection-free Server-Sent Events (<c>text/event-stream</c>).</summary>
      public Task WriteServerSentEventsAsync<T>(
         IAsyncEnumerable<T> stream,
         JsonTypeInfo<T> jsonTypeInfo,
         string eventName = "message",
         CancellationToken ct = default)
         => http.WriteServerSentEventsAsync(stream, jsonTypeInfo, eventName, pipelineContext: null, requestName: null, ct);

      /// <summary>Streams an <see cref="IAsyncEnumerable{T}"/> directly over <c>Response.BodyWriter</c> as reflection-free Server-Sent Events (<c>text/event-stream</c>) with structured fault shielding and exception observation.</summary>
      public async Task WriteServerSentEventsAsync<T>(
         IAsyncEnumerable<T> stream,
         JsonTypeInfo<T> jsonTypeInfo,
         string eventName,
         PipelineContext? pipelineContext,
         string? requestName,
         CancellationToken ct = default)
      {
         ArgumentNullException.ThrowIfNull(http);
         ArgumentNullException.ThrowIfNull(stream);
         ArgumentNullException.ThrowIfNull(jsonTypeInfo);

         if (http.Response.HasStarted)
         {
            return;
         }

         var normalizedEventName = string.IsNullOrWhiteSpace(eventName) ? "message" : eventName;

         if (normalizedEventName.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
         {
            throw new ArgumentException("SSE event name cannot contain carriage return, newline, or null characters.", nameof(eventName));
         }

         http.Response.StatusCode = StatusCodes.Status200OK;
         http.Response.ContentType = "text/event-stream; charset=utf-8";
         http.Response.Headers.CacheControl = "no-cache, no-store";

         var eventNameBytes = Encoding.UTF8.GetBytes(normalizedEventName);
         var writer = http.Response.BodyWriter;
         var writerOptions = new JsonWriterOptions
         {
            Indented = false,
            Encoder = jsonTypeInfo.Options.Encoder
         };

         using var frameBuffer = new SseFrameBufferWriter(256);
         using var jsonWriter = new Utf8JsonWriter(frameBuffer, writerOptions);
         var wroteAnyFrame = false;

         try
         {
            await foreach (var item in stream.WithCancellation(ct).ConfigureAwait(false))
            {
               frameBuffer.Reset();
               jsonWriter.Reset(frameBuffer);
               JsonSerializer.Serialize(jsonWriter, item, jsonTypeInfo);
               jsonWriter.Flush();

               var payloadSpan = frameBuffer.WrittenSpan;

               if (payloadSpan.IndexOfAny((byte)'\r', (byte)'\n') >= 0)
               {
                  throw new InvalidOperationException("Serialized SSE JSON payload cannot contain raw carriage return or newline characters.");
               }

               wroteAnyFrame = true;

               writer.Write(SseEventPrefix);
               writer.Write(eventNameBytes);
               writer.Write(SseDataPrefix);
               writer.Write(payloadSpan);
               writer.Write(SseTerminator);

               var flush = await writer.FlushAsync(ct).ConfigureAwait(false);

               if (flush.IsCompleted || flush.IsCanceled)
               {
                  break;
               }
            }
         }
         catch (OperationCanceledException) when (ct.IsCancellationRequested)
         {
            throw;
         }
         catch (PipelineAuthorizationException authEx)
         {
            if (!wroteAnyFrame && !http.Response.HasStarted)
            {
               await http.WritePipelineErrorAsync(authEx.Error, ct).ConfigureAwait(false);
               return;
            }

            http.Abort();
         }
         catch (Exception ex)
         {
            var services = http.RequestServices;
            services?.GetService<PipelineMetrics>()?.RecordUnhandledException();

            var observer = services?.GetService<IPipelineExceptionObserver>();

            if (observer is not null)
            {
               var ctx = pipelineContext;

               if (ctx is null)
               {
                  ctx = new PipelineContext();
                  ctx.Initialize(http.ToPipelineTransport(), 0);
                  ctx.RequestName = requestName ?? normalizedEventName;
                  ctx.RequestServices = services;
               }

               try
               {
                  observer.OnException(ex, requestName ?? ctx.RequestName, ctx);
               }
               catch
               {
                  // ignored
               }
            }

            if (!wroteAnyFrame && !http.Response.HasStarted)
            {
               var localizer = services?.GetService<IPipelineLocalizer>();
               var language = pipelineContext?.Language;

               if (string.IsNullOrEmpty(language))
               {
                  var langOptions = services?.GetService<LanguageOptions>();
                  var rawAcceptLang = http.Request.Headers.AcceptLanguage.ToString();
                  language = langOptions is not null && !string.IsNullOrEmpty(rawAcceptLang)
                     ? AcceptLanguageParser.Negotiate(rawAcceptLang, langOptions.SupportedLanguages) ?? langOptions.DefaultLanguage
                     : (langOptions?.DefaultLanguage ?? "en");
               }

               var message = localizer is not null
                  ? localizer.GetString(language, "unexpected")
                  : "An unexpected error occurred.";

               await http.WritePipelineErrorAsync(PipelineError.Unexpected("pipeline.unexpected", message), ct).ConfigureAwait(false);
               return;
            }

            http.Abort();
         }
      }
   }

   /// <summary>Maps a transport-neutral <see cref="PipelineErrorKind"/> to its standard HTTP status code.</summary>
   public static int MapStatusCode(PipelineErrorKind kind)
      => kind switch
      {
         PipelineErrorKind.Validation => StatusCodes.Status400BadRequest,
         PipelineErrorKind.Unauthorized => StatusCodes.Status401Unauthorized,
         PipelineErrorKind.Forbidden => StatusCodes.Status403Forbidden,
         PipelineErrorKind.NotFound => StatusCodes.Status404NotFound,
         PipelineErrorKind.Conflict => StatusCodes.Status409Conflict,
         PipelineErrorKind.RateLimited => StatusCodes.Status429TooManyRequests,
         PipelineErrorKind.Unavailable => StatusCodes.Status503ServiceUnavailable,
         _ => StatusCodes.Status500InternalServerError
      };
}
