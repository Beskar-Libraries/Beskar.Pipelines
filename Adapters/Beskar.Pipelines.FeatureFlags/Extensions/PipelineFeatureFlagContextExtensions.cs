using System.Buffers;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Options;

namespace Beskar.Pipelines.FeatureFlags.Extensions;

/// <summary>
/// Convenience extensions projecting <see cref="PipelineContext"/> into a <see cref="FlagContext"/> for <c>Beskar.FeatureFlags</c> evaluation.
/// </summary>
public static class PipelineFeatureFlagContextExtensions
{
   private static readonly SearchValues<char> AllowedAppVersionChars =
      SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz.-+");

   extension(PipelineContext context)
   {
      /// <summary>
      /// Builds a <see cref="FlagContext"/> from the current <see cref="PipelineContext"/> principal and optional <paramref name="options"/>.
      /// Returns <see cref="FlagContext.Empty"/> with zero allocations when no identity or configured metadata is present.
      /// </summary>
      public FlagContext ToFlagContext(PipelineFeatureFlagOptions? options = null)
      {
         ArgumentNullException.ThrowIfNull(context);

         var principal = context.Principal;
         var userId = principal.IsAuthenticated && !string.IsNullOrEmpty(principal.UserId) ? principal.UserId : null;
         var tenantId = principal.IsAuthenticated && !string.IsNullOrEmpty(principal.TenantId) ? principal.TenantId : null;
         var sessionId = principal.IsAuthenticated && !string.IsNullOrEmpty(principal.TokenId)
            ? principal.TokenId
            : (options?.UseCorrelationIdAsAnonymousSessionId == true && !string.IsNullOrEmpty(context.CorrelationId)
               ? context.CorrelationId
               : null);

         var env = string.IsNullOrEmpty(options?.Environment) ? null : options.Environment;
         var region = string.IsNullOrEmpty(options?.Region) ? null : options.Region;
         string? appVersion = null;

         if (options is not null
            && !string.IsNullOrEmpty(options.AppVersionHeaderName)
            && context.Transport.TryGetMetadata(options.AppVersionHeaderName, out var rawVersion)
            && TryNormalizeAppVersion(rawVersion, out var normalizedVersion))
         {
            appVersion = normalizedVersion;
         }

         var includeLang = options?.IncludeLanguageAttribute == true && !string.IsNullOrEmpty(context.Language);

         FlagContext flagContext;

         if (userId is null
            && tenantId is null
            && sessionId is null
            && env is null
            && region is null
            && appVersion is null
            && !includeLang)
         {
            flagContext = FlagContext.Empty;
         }
         else
         {
            Dictionary<string, string>? attributes = null;

            if (includeLang)
            {
               attributes = new Dictionary<string, string>(1, StringComparer.OrdinalIgnoreCase)
               {
                  ["language"] = context.Language
               };
            }

            flagContext = new FlagContext
            {
               UserId = userId,
               TenantId = tenantId,
               Environment = env,
               Region = region,
               AppVersion = appVersion,
               SessionId = sessionId,
               Attributes = attributes
            };
         }

         if (options?.ContextEnricher is { } enricher)
         {
            flagContext = enricher(context, flagContext) ?? flagContext;
         }

         return flagContext;
      }
   }

   private static bool TryNormalizeAppVersion(string? raw, out string normalized)
   {
      if (string.IsNullOrEmpty(raw))
      {
         normalized = string.Empty;
         return false;
      }

      var trimmed = raw.AsSpan().Trim(' ');

      if (trimmed.IsEmpty
         || trimmed.Length > PipelineFeatureFlagOptions.MaxAppVersionLength
         || trimmed.ContainsAnyExcept(AllowedAppVersionChars))
      {
         normalized = string.Empty;
         return false;
      }

      normalized = trimmed.Length == raw.Length ? raw : new string(trimmed);
      return true;
   }
}
