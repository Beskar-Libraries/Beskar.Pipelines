using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.AspNetCore.Http;

namespace Beskar.Pipelines.AspNetCore.Http;

/// <summary>
/// Allocation-conscious, reflection-free parameter binding helpers invoked by compile-time generated HTTP endpoints.
/// </summary>
public static class PipelineHttpBindingHelper
{
   private const NumberStyles DecimalStyles =
      NumberStyles.AllowLeadingWhite
      | NumberStyles.AllowTrailingWhite
      | NumberStyles.AllowLeadingSign
      | NumberStyles.AllowDecimalPoint;

   /// <summary>Extracts a raw string from route values.</summary>
   public static bool TryGetRouteString(HttpContext http, string name, [NotNullWhen(true)] out string? value)
   {
      ArgumentNullException.ThrowIfNull(http);
      ArgumentException.ThrowIfNullOrEmpty(name);

      if (http.Request.RouteValues.TryGetValue(name, out var raw) && raw is not null)
      {
         value = Convert.ToString(raw, CultureInfo.InvariantCulture);
         return value is not null;
      }

      value = null;
      return false;
   }

   /// <summary>Extracts a raw string from query parameters.</summary>
   public static bool TryGetQueryString(HttpContext http, string name, [NotNullWhen(true)] out string? value)
   {
      ArgumentNullException.ThrowIfNull(http);
      ArgumentException.ThrowIfNullOrEmpty(name);

      if (http.Request.Query.TryGetValue(name, out var values) && values.Count > 0)
      {
         value = values[0];
         return value is not null;
      }

      value = null;
      return false;
   }

   /// <summary>Extracts a raw string from request headers.</summary>
   public static bool TryGetHeaderString(HttpContext http, string name, [NotNullWhen(true)] out string? value)
   {
      ArgumentNullException.ThrowIfNull(http);
      ArgumentException.ThrowIfNullOrEmpty(name);

      if (http.Request.Headers.TryGetValue(name, out var values) && values.Count > 0)
      {
         value = values.Count == 1 ? values[0] : values.ToString();
         return value is not null;
      }

      value = null;
      return false;
   }

   /// <summary>Extracts a raw string from request cookies.</summary>
   public static bool TryGetCookieString(HttpContext http, string name, [NotNullWhen(true)] out string? value)
   {
      ArgumentNullException.ThrowIfNull(http);
      ArgumentException.ThrowIfNullOrEmpty(name);

      return http.Request.Cookies.TryGetValue(name, out value);
   }

   /// <summary>Extracts a raw string from a parsed HTTP form collection.</summary>
   public static bool TryGetFormString(IFormCollection form, string name, [NotNullWhen(true)] out string? value)
   {
      ArgumentNullException.ThrowIfNull(form);
      ArgumentException.ThrowIfNullOrEmpty(name);

      if (form.TryGetValue(name, out var values) && values.Count > 0)
      {
         value = values.Count == 1 ? values[0] : values.ToString();
         return value is not null;
      }

      value = null;
      return false;
   }

   /// <summary>Parses a 32-bit integer using <see cref="CultureInfo.InvariantCulture"/>.</summary>
   public static bool TryParseInt32(string? raw, out int value)
      => int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

   /// <summary>Parses a 64-bit integer using <see cref="CultureInfo.InvariantCulture"/>.</summary>
   public static bool TryParseInt64(string? raw, out long value)
      => long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

   /// <summary>Parses a boolean value.</summary>
   public static bool TryParseBoolean(string? raw, out bool value)
      => bool.TryParse(raw, out value);

   /// <summary>Parses a <see cref="Guid"/> using <see cref="CultureInfo.InvariantCulture"/>.</summary>
   public static bool TryParseGuid(string? raw, out Guid value)
      => Guid.TryParse(raw, CultureInfo.InvariantCulture, out value);

   /// <summary>Parses a finite <see cref="double"/> using <see cref="CultureInfo.InvariantCulture"/> (rejecting <see cref="double.NaN"/> and infinities).</summary>
   public static bool TryParseDouble(string? raw, out double value)
   {
      if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
         && double.IsFinite(value))
      {
         return true;
      }

      value = 0;
      return false;
   }

   /// <summary>Parses a <see cref="decimal"/> using <see cref="CultureInfo.InvariantCulture"/> without thousands separators.</summary>
   public static bool TryParseDecimal(string? raw, out decimal value)
      => decimal.TryParse(raw, DecimalStyles, CultureInfo.InvariantCulture, out value);

   /// <summary>Parses a <see cref="DateTimeOffset"/> using <see cref="CultureInfo.InvariantCulture"/> and ISO-8601 round-trip semantics, defaulting offsetless timestamps to UTC.</summary>
   public static bool TryParseDateTimeOffset(string? raw, out DateTimeOffset value)
      => DateTimeOffset.TryParse(
         raw,
         CultureInfo.InvariantCulture,
         DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
         out value);

   /// <summary>Parses a <see cref="DateOnly"/> using <see cref="CultureInfo.InvariantCulture"/>.</summary>
   public static bool TryParseDateOnly(string? raw, out DateOnly value)
      => DateOnly.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);

   /// <summary>Parses a <see cref="TimeOnly"/> using <see cref="CultureInfo.InvariantCulture"/>.</summary>
   public static bool TryParseTimeOnly(string? raw, out TimeOnly value)
      => TimeOnly.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);

   /// <summary>Parses any <see cref="ISpanParsable{TSelf}"/> type using <see cref="CultureInfo.InvariantCulture"/>.</summary>
   public static bool TryParseSpanParsable<T>(string? raw, [MaybeNullWhen(false)] out T value)
      where T : ISpanParsable<T>
   {
      if (raw is null)
      {
         value = default;
         return false;
      }

      return T.TryParse(raw.AsSpan(), CultureInfo.InvariantCulture, out value);
   }

   /// <summary>Parses a defined <typeparamref name="TEnum"/> value (or valid combined <see cref="FlagsAttribute"/> bits) case-insensitively without accepting undefined integer values.</summary>
   public static bool TryParseEnum<TEnum>(string? raw, out TEnum value)
      where TEnum : struct, Enum
   {
      if (Enum.TryParse(raw, ignoreCase: true, out TEnum parsed))
      {
         if (Enum.IsDefined(parsed))
         {
            value = parsed;
            return true;
         }

         if (EnumMetadataCache<TEnum>.IsFlags)
         {
            var bits = ConvertEnumToUInt64(parsed);

            if ((bits & ~EnumMetadataCache<TEnum>.DefinedMask) == 0 && bits != 0)
            {
               value = parsed;
               return true;
            }
         }
      }

      value = default;
      return false;
   }

   /// <summary>Resolves a source-generated <see cref="JsonTypeInfo{T}"/> from <paramref name="context"/> with a clear error when unregistered.</summary>
   public static JsonTypeInfo<T> GetRequiredTypeInfo<T>(JsonSerializerContext context)
   {
      ArgumentNullException.ThrowIfNull(context);

      if (context.GetTypeInfo(typeof(T)) is JsonTypeInfo<T> info)
      {
         return info;
      }

      throw new InvalidOperationException($"Type '{typeof(T).FullName}' is not registered on JsonSerializerContext '{context.GetType().FullName}'. Add [JsonSerializable(typeof({typeof(T).Name}))].");
   }

   /// <summary>Deserializes a JSON request body cleanly using <paramref name="typeInfo"/>, enforcing <c>application/json</c> and returning a validation error on malformed JSON.</summary>
   public static async ValueTask<(bool Success, T Value, PipelineError Error)> TryReadJsonBodyAsync<T>(
      HttpContext http,
      JsonTypeInfo<T> typeInfo,
      CancellationToken ct)
   {
      ArgumentNullException.ThrowIfNull(http);
      ArgumentNullException.ThrowIfNull(typeInfo);

      if (!http.Request.HasJsonContentType())
      {
         return (false, default!, PipelineError.Validation("http.json_required", "Request Content-Type must be application/json."));
      }

      try
      {
         var parsed = await JsonSerializer.DeserializeAsync(http.Request.Body, typeInfo, ct).ConfigureAwait(false);

         if (parsed is null && default(T) is null)
         {
            return (false, default!, PipelineError.Validation("http.body_required", "Request body is required."));
         }

         return (true, parsed!, default);
      }
      catch (JsonException)
      {
         return (false, default!, PipelineError.Validation("http.invalid_json", "Request body contains invalid JSON."));
      }
      catch (BadHttpRequestException) when (!ct.IsCancellationRequested)
      {
         return (false, default!, PipelineError.Validation("http.invalid_body", "Request body could not be read or exceeded size limits."));
      }
      catch (IOException) when (!ct.IsCancellationRequested)
      {
         return (false, default!, PipelineError.Validation("http.invalid_body", "Request body stream ended unexpectedly."));
      }
   }

   /// <summary>Reads a URL-encoded or multipart HTTP form body cleanly, returning a validation error on missing or malformed form content.</summary>
   public static async ValueTask<(bool Success, IFormCollection? Form, PipelineError Error)> TryReadFormAsync(
      HttpContext http,
      CancellationToken ct)
   {
      ArgumentNullException.ThrowIfNull(http);

      if (!http.Request.HasFormContentType)
      {
         return (false, null, PipelineError.Validation("http.form_required", "Request Content-Type must be application/x-www-form-urlencoded or multipart/form-data."));
      }

      try
      {
         var form = await http.Request.ReadFormAsync(ct).ConfigureAwait(false);
         return (true, form, default);
      }
      catch (InvalidDataException)
      {
         return (false, null, PipelineError.Validation("http.invalid_form", "Request body contains malformed form data."));
      }
      catch (BadHttpRequestException) when (!ct.IsCancellationRequested)
      {
         return (false, null, PipelineError.Validation("http.invalid_form", "Request form body could not be read or exceeded size limits."));
      }
      catch (IOException) when (!ct.IsCancellationRequested)
      {
         return (false, null, PipelineError.Validation("http.invalid_form", "Request form stream ended unexpectedly."));
      }
   }

   /// <summary>Creates a standardized binding validation error for a missing or invalid route, query, header, or cookie parameter.</summary>
   public static PipelineError CreateBindingError(string source, string paramName)
      => PipelineError.Validation("http.invalid_parameter", $"Missing or invalid {source} parameter '{paramName}'.");

   private static ulong ConvertEnumToUInt64<TEnum>(TEnum value)
      where TEnum : struct, Enum
      => Unsafe.SizeOf<TEnum>() switch
      {
         1 => Unsafe.As<TEnum, byte>(ref value),
         2 => Unsafe.As<TEnum, ushort>(ref value),
         4 => Unsafe.As<TEnum, uint>(ref value),
         8 => Unsafe.As<TEnum, ulong>(ref value),
         _ => 0UL
      };

   private static class EnumMetadataCache<TEnum>
      where TEnum : struct, Enum
   {
      public static readonly bool IsFlags = typeof(TEnum).IsDefined(typeof(FlagsAttribute), inherit: false);
      public static readonly ulong DefinedMask = ComputeDefinedMask();

      private static ulong ComputeDefinedMask()
      {
         ulong mask = 0;

         foreach (var val in Enum.GetValues<TEnum>())
         {
            mask |= ConvertEnumToUInt64(val);
         }

         return mask;
      }
   }
}
