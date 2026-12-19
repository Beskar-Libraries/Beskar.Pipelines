using Beskar.Pipelines.Contracts.Enums;

namespace Beskar.Pipelines.FeatureFlags.Attributes;

/// <summary>
/// Gates a pipeline command or query behind a boolean <c>Beskar.FeatureFlags</c> flag evaluated at compile-time wired stage order 310 (after authentication, before rate limits and handlers).
/// Multiple attributes may be applied to require all specified flags to evaluate to <see langword="true"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false, AllowMultiple = true)]
public sealed class FeatureGateAttribute : Attribute
{
   private PipelineErrorKind _errorKind = PipelineErrorKind.Unavailable;
   private int _retryAfterSeconds;

   /// <summary>Initializes a <see cref="FeatureGateAttribute"/> requiring <paramref name="flagKey"/> to evaluate to <see langword="true"/>.</summary>
   public FeatureGateAttribute(string flagKey)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(flagKey);
      FlagKey = flagKey;
   }

   /// <summary>Boolean feature flag key evaluated against <c>IFlagEvaluator</c>.</summary>
   public string FlagKey { get; }

   /// <summary>Deterministic evaluation priority when multiple <see cref="FeatureGateAttribute"/> attributes are applied (lower values run first; ties break alphabetically by <see cref="FlagKey"/>).</summary>
   public int Order { get; set; }

   /// <summary>Fallback boolean value used if <see cref="FlagKey"/> is not defined in the store (defaults to <see langword="false"/>, failing closed).</summary>
   public bool DefaultValue { get; set; }

   /// <summary>Optional localized error code override (defaults to <see cref="Options.PipelineFeatureFlagOptions.DefaultErrorCode"/>).</summary>
   public string? ErrorCode { get; set; }

   /// <summary>Optional <see cref="PipelineErrorKind"/> returned when gated off (for example, <see cref="PipelineErrorKind.NotFound"/> to dark-launch endpoints as HTTP 404).</summary>
   public PipelineErrorKind ErrorKind
   {
      get => _errorKind;
      set
      {
         _errorKind = value;
         HasCustomErrorKind = true;
      }
   }

   /// <summary>Optional RFC 9110 <c>Retry-After</c> hint in seconds when blocked with <see cref="PipelineErrorKind.Unavailable"/>.</summary>
   public int RetryAfterSeconds
   {
      get => _retryAfterSeconds;
      set
      {
         _retryAfterSeconds = value;
         HasCustomRetryAfter = true;
      }
   }

   internal bool HasCustomErrorKind { get; private set; }

   internal bool HasCustomRetryAfter { get; private set; }
}
