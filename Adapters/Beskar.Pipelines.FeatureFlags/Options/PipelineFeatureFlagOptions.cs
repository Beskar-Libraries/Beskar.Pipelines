using System.Buffers;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.FeatureFlags.Options;

/// <summary>
/// Configuration options for <see cref="Stages.FeatureGateStage{TRequest, TResponse}"/> and <see cref="FlagContext"/> projection.
/// </summary>
public sealed class PipelineFeatureFlagOptions
{
   /// <summary>Maximum permitted character length for client-supplied app version metadata values.</summary>
   public const int MaxAppVersionLength = 64;

   private static readonly SearchValues<char> AllowedHeaderNameChars =
      SearchValues.Create("!#$%&'*+-.^_`|~0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

   private string _blockedReasonHeaderName = "X-Feature-Gate-Reason";

   /// <summary>Optional deployment environment populated on <see cref="FlagContext.Environment"/> (for example, <c>prod</c> or <c>staging</c>).</summary>
   public string? Environment { get; set; }

   /// <summary>Optional cluster region or zone populated on <see cref="FlagContext.Region"/> (for example, <c>eu-central-1</c>).</summary>
   public string? Region { get; set; }

   /// <summary>
   /// Optional transport metadata/header name read into <see cref="FlagContext.AppVersion"/> for SemVer targeting rules (defaults to <see langword="null"/>, disabled).
   /// Set explicitly (for example, <c>"X-App-Version"</c>) only for non-security rollout targeting; client-supplied headers must not guard sensitive authorization checks.
   /// </summary>
   public string? AppVersionHeaderName { get; set; }

   /// <summary>
   /// Whether anonymous requests may fall back to <see cref="PipelineContext.CorrelationId"/> as <see cref="FlagContext.SessionId"/> (defaults to <see langword="false"/> to prevent client-controlled <c>X-Correlation-Id</c> rollout brute-forcing).
   /// </summary>
   public bool UseCorrelationIdAsAnonymousSessionId { get; set; }

   /// <summary>Default localized error code returned when a gate evaluates to <see langword="false"/> (defaults to <c>feature.disabled</c>).</summary>
   public string DefaultErrorCode { get; set; } = "feature.disabled";

   /// <summary>Default <see cref="PipelineErrorKind"/> returned when a gate evaluates to <see langword="false"/> (defaults to <see cref="PipelineErrorKind.Unavailable"/>).</summary>
   public PipelineErrorKind DefaultErrorKind { get; set; } = PipelineErrorKind.Unavailable;

   /// <summary>Optional default RFC 9110 <c>Retry-After</c> seconds hint when a gate blocks execution.</summary>
   public int? DefaultRetryAfterSeconds { get; set; }

   /// <summary>Whether to attach the negotiated pipeline <c>language</c> as a custom <see cref="FlagContext"/> attribute (defaults to <see langword="false"/> to avoid per-request dictionary allocations).</summary>
   public bool IncludeLanguageAttribute { get; set; }

   /// <summary>Whether to emit a diagnostic response metadata header with the <c>FlagEvaluationReason</c> when blocked (defaults to <see langword="false"/> to avoid leaking internal flag mechanics).</summary>
   public bool WriteBlockedReasonHeader { get; set; }

   /// <summary>Response metadata/header name used when <see cref="WriteBlockedReasonHeader"/> is enabled.</summary>
   public string BlockedReasonHeaderName
   {
      get => _blockedReasonHeaderName;
      set
      {
         if (!string.IsNullOrEmpty(value) && value.AsSpan().ContainsAnyExcept(AllowedHeaderNameChars))
         {
            throw new ArgumentException("Header name contains invalid RFC 9110 token characters.", nameof(value));
         }

         _blockedReasonHeaderName = value ?? string.Empty;
      }
   }

   /// <summary>Optional custom enricher transforming the projected <see cref="FlagContext"/> before flag evaluation.</summary>
   public Func<PipelineContext, FlagContext, FlagContext>? ContextEnricher { get; set; }

   /// <summary>Optional callback invoked with <c>(flagKey, evaluation, context)</c> whenever a feature gate blocks a request.</summary>
   public Action<string, FlagEvaluation<bool>, PipelineContext>? OnGateBlocked { get; set; }
}
