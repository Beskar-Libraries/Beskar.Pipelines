using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Localization;

/// <summary>
/// Lock-free <see cref="FrozenDictionary{TKey, TValue}"/> localizer preloaded with built-in pipeline error translations and custom entries.
/// </summary>
public sealed class DictionaryPipelineLocalizer : IPipelineLocalizer
{
   private readonly FrozenDictionary<string, FrozenDictionary<string, string>> _catalog;
   private readonly string _defaultLanguage;

   /// <summary>Initializes a new <see cref="DictionaryPipelineLocalizer"/> with built-in messages merged with optional <paramref name="customTranslations"/>.</summary>
   public DictionaryPipelineLocalizer(
      string defaultLanguage = "en",
      IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? customTranslations = null)
   {
      _defaultLanguage = string.IsNullOrWhiteSpace(defaultLanguage) ? "en" : defaultLanguage;

      var merged = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
      {
         ["en"] = new(StringComparer.Ordinal)
         {
            ["auth.unauthorized"] = "Authentication is required.",
            ["auth.invalid_token"] = "Your session or access token is invalid or expired.",
            ["auth.forbidden"] = "You do not have permission to perform this action.",
            ["auth.csrf_rejected"] = "Cross-site cookie request blocked by CSRF protection.",
            ["ratelimit.exceeded"] = "Too many requests. Please try again shortly.",
            ["validation.failed"] = "One or more input values are invalid.",
            ["not_found"] = "The requested resource was not found.",
            ["unexpected"] = "An unexpected error occurred.",
            ["pipeline.timeout"] = "The request timed out before completing.",
            ["idempotency.key_required"] = "An Idempotency-Key header is required for this operation.",
            ["idempotency.invalid_key"] = "The Idempotency-Key header is invalid or exceeds the maximum length.",
            ["idempotency.in_progress"] = "A request with this Idempotency-Key is already in progress.",
            ["idempotency.payload_mismatch"] = "This Idempotency-Key was already used with a different request payload.",
            ["pipeline.concurrency_exceeded"] = "The server is temporarily busy. Please retry shortly.",
            ["feature.disabled"] = "This feature is currently unavailable."
         },
         ["de"] = new(StringComparer.Ordinal)
         {
            ["auth.unauthorized"] = "Authentifizierung erforderlich.",
            ["auth.invalid_token"] = "Ihre Sitzung oder Ihr Zugriffstoken ist ungültig oder abgelaufen.",
            ["auth.forbidden"] = "Sie haben keine Berechtigung für diese Aktion.",
            ["auth.csrf_rejected"] = "Websiteübergreifende Cookie-Anfrage wurde durch den CSRF-Schutz blockiert.",
            ["ratelimit.exceeded"] = "Zu viele Anfragen. Bitte versuchen Sie es gleich erneut.",
            ["validation.failed"] = "Mindestens ein Eingabewert ist ungültig.",
            ["not_found"] = "Die angeforderte Ressource wurde nicht gefunden.",
            ["unexpected"] = "Ein unerwarteter Fehler ist aufgetreten.",
            ["pipeline.timeout"] = "Zeitüberschreitung bei der Verarbeitung der Anfrage.",
            ["idempotency.key_required"] = "Für diesen Vorgang ist ein Idempotency-Key erforderlich.",
            ["idempotency.invalid_key"] = "Der Idempotency-Key-Header ist ungültig oder überschreitet die maximale Länge.",
            ["idempotency.in_progress"] = "Eine Anfrage mit diesem Idempotency-Key wird bereits verarbeitet.",
            ["idempotency.payload_mismatch"] = "Dieser Idempotency-Key wurde bereits mit anderen Anfragedaten verwendet.",
            ["pipeline.concurrency_exceeded"] = "Der Server ist vorübergehend ausgelastet. Bitte versuchen Sie es kurz darauf erneut.",
            ["feature.disabled"] = "Diese Funktion ist derzeit nicht verfügbar."
         },
         ["es"] = new(StringComparer.Ordinal)
         {
            ["auth.unauthorized"] = "Se requiere autenticación.",
            ["auth.invalid_token"] = "Tu sesión o token de acceso no es válido o ha expirado.",
            ["auth.forbidden"] = "No tienes permiso para realizar esta acción.",
            ["auth.csrf_rejected"] = "Solicitud con cookie bloqueada por la protección CSRF.",
            ["ratelimit.exceeded"] = "Demasiadas solicitudes. Inténtalo de nuevo en breve.",
            ["validation.failed"] = "Uno o más valores de entrada no son válidos.",
            ["not_found"] = "No se encontró el recurso solicitado.",
            ["unexpected"] = "Ocurrió un error inesperado.",
            ["pipeline.timeout"] = "La solicitud superó el tiempo de espera.",
            ["idempotency.key_required"] = "Se requiere una cabecera Idempotency-Key para esta operación.",
            ["idempotency.invalid_key"] = "La cabecera Idempotency-Key no es válida o supera la longitud máxima.",
            ["idempotency.in_progress"] = "Ya hay una solicitud en curso con esta Idempotency-Key.",
            ["idempotency.payload_mismatch"] = "Esta Idempotency-Key ya se utilizó con una carga de solicitud diferente.",
            ["pipeline.concurrency_exceeded"] = "El servidor está temporalmente ocupado. Inténtalo de nuevo en breve.",
            ["feature.disabled"] = "Esta función no está disponible actualmente."
         }
      };

      if (customTranslations is not null)
      {
         foreach (var langPair in customTranslations)
         {
            if (!merged.TryGetValue(langPair.Key, out var bucket))
            {
               bucket = new Dictionary<string, string>(StringComparer.Ordinal);
               merged[langPair.Key] = bucket;
            }

            foreach (var entry in langPair.Value)
            {
               bucket[entry.Key] = entry.Value;
            }
         }
      }

      var frozen = new Dictionary<string, FrozenDictionary<string, string>>(merged.Count, StringComparer.OrdinalIgnoreCase);

      foreach (var pair in merged)
      {
         frozen[pair.Key] = pair.Value.ToFrozenDictionary(StringComparer.Ordinal);
      }

      _catalog = frozen.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
   }

   /// <inheritdoc />
   public string GetString(string language, string key)
   {
      if (string.IsNullOrEmpty(key))
      {
         return key ?? string.Empty;
      }

      if (!string.IsNullOrEmpty(language) && TryGetWithSubtagFallback(language, key, out var localized))
      {
         return localized;
      }

      if (TryGetWithSubtagFallback(_defaultLanguage, key, out var fallback))
      {
         return fallback;
      }

      if (!string.Equals(_defaultLanguage, "en", StringComparison.OrdinalIgnoreCase)
         && _catalog.TryGetValue("en", out var englishBucket)
         && englishBucket.TryGetValue(key, out var english))
      {
         return english;
      }

      return key;
   }

   private bool TryGetWithSubtagFallback(string language, string key, [NotNullWhen(true)] out string? value)
   {
      var span = language.AsSpan().Trim();

      if (!span.IsEmpty)
      {
         var lookup = _catalog.GetAlternateLookup<ReadOnlySpan<char>>();

         while (true)
         {
            if (lookup.TryGetValue(span, out var bucket) && bucket.TryGetValue(key, out value))
            {
               return true;
            }

            var dash = span.LastIndexOf('-');

            if (dash <= 0)
            {
               break;
            }

            span = span[..dash];
         }
      }

      value = null;
      return false;
   }
}
