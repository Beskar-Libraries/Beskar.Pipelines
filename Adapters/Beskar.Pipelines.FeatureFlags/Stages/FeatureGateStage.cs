using System.Reflection;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;
using Beskar.Pipelines.FeatureFlags.Extensions;
using Beskar.Pipelines.FeatureFlags.Interfaces;
using Beskar.Pipelines.FeatureFlags.Models;
using Beskar.Pipelines.FeatureFlags.Options;

namespace Beskar.Pipelines.FeatureFlags.Stages;

/// <summary>
/// Compile-time conditional feature gating stage evaluating one or more <see cref="FeatureGateAttribute"/> rules against <see cref="IFlagEvaluator"/>
/// immediately after authentication (order 310) so tenant, user, and percentage rollout rules execute with a populated principal.
/// </summary>
[PipelineStage(310, RequiresAttribute = typeof(FeatureGateAttribute))]
public sealed class FeatureGateStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
   where TResponse : IPipelineFailureFactory<TResponse>
{
   private static readonly FeatureGateAttribute[] CachedAttributes =
      [.. typeof(TRequest).GetCustomAttributes<FeatureGateAttribute>(inherit: false)];

   private readonly IFlagEvaluator _evaluator;
   private readonly IPipelineLocalizer _localizer;
   private readonly PipelineFeatureFlagOptions _options;
   private readonly ResolvedFeatureGate[] _gates;

   /// <summary>Initializes a new <see cref="FeatureGateStage{TRequest, TResponse}"/>.</summary>
   public FeatureGateStage(
      IFlagEvaluator evaluator,
      IPipelineLocalizer localizer,
      PipelineFeatureFlagOptions? options = null)
   {
      ArgumentNullException.ThrowIfNull(evaluator);
      ArgumentNullException.ThrowIfNull(localizer);

      _evaluator = evaluator;
      _localizer = localizer;
      _options = options ?? new PipelineFeatureFlagOptions();
      _gates = BuildResolvedGates(_options);
   }

   /// <inheritdoc />
   public ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      if (_gates.Length == 0)
      {
         return next.InvokeAsync(request, context, ct);
      }

      FlagContext? flagContext = null;
      var snapshot = _evaluator.GetSnapshot();

      for (var i = 0; i < _gates.Length; i++)
      {
         var gate = _gates[i];
         var usedEmptyFastPath = CanEvaluateWithoutContext(snapshot, gate.FlagKey);
         var effectiveContext = usedEmptyFastPath
            ? FlagContext.Empty
            : (flagContext ??= BuildFlagContext(request, context));

         var evaluation = _evaluator.EvaluateBool(gate.FlagKey, gate.DefaultValue, effectiveContext);

         if (usedEmptyFastPath)
         {
            var postSnapshot = _evaluator.GetSnapshot();

            if (!ReferenceEquals(postSnapshot, snapshot)
               && (postSnapshot is null
                  || postSnapshot.Version != snapshot!.Version
                  || !CanEvaluateWithoutContext(postSnapshot, gate.FlagKey)))
            {
               snapshot = postSnapshot;
               effectiveContext = flagContext ??= BuildFlagContext(request, context);
               evaluation = _evaluator.EvaluateBool(gate.FlagKey, gate.DefaultValue, effectiveContext);
            }
         }

         if (!evaluation.Value)
         {
            context.SuppressRetry = true;

            if (_options.WriteBlockedReasonHeader && !string.IsNullOrEmpty(_options.BlockedReasonHeaderName))
            {
               context.Transport.SetResponseMetadata(_options.BlockedReasonHeaderName, evaluation.Reason.ToFastString());
            }

            if (_options.OnGateBlocked is { } onGateBlocked)
            {
               try
               {
                  onGateBlocked(gate.FlagKey, evaluation, context);
               }
               catch
               {
                  // ignored
               }
            }

            var message = _localizer.GetString(context.Language, gate.ErrorCode);
            var error = new PipelineError(gate.ErrorKind, gate.ErrorCode, message, gate.RetryAfterSeconds);

            return ValueTask.FromResult(TResponse.FromError(error));
         }
      }

      return next.InvokeAsync(request, context, ct);
   }

   private static bool CanEvaluateWithoutContext(FlagSnapshot? snapshot, string flagKey)
   {
      if (snapshot is null)
      {
         return false;
      }

      if (snapshot.GlobalKillSwitchActive)
      {
         return true;
      }

      return snapshot.TryGet(flagKey, out var definition)
         && definition is not null
         && (definition.KillSwitchActive || !definition.Enabled || definition.IsFastFallthrough);
   }

   private FlagContext BuildFlagContext(TRequest request, PipelineContext context)
   {
      var flagContext = context.ToFlagContext(_options);

      if (request is IFeatureFlagContextContributor contributor)
      {
         flagContext = contributor.EnrichFlagContext(flagContext, context) ?? flagContext;
      }

      return flagContext;
   }

   private static ResolvedFeatureGate[] BuildResolvedGates(PipelineFeatureFlagOptions options)
   {
      if (CachedAttributes.Length == 0)
      {
         return [];
      }

      var defaultCode = string.IsNullOrWhiteSpace(options.DefaultErrorCode)
         ? "feature.disabled"
         : options.DefaultErrorCode;

      var resolved = new ResolvedFeatureGate[CachedAttributes.Length];

      for (var i = 0; i < CachedAttributes.Length; i++)
      {
         var attr = CachedAttributes[i];
         var code = !string.IsNullOrWhiteSpace(attr.ErrorCode) ? attr.ErrorCode : defaultCode;
         var kind = attr.HasCustomErrorKind ? attr.ErrorKind : options.DefaultErrorKind;

         int? retryAfter = attr.HasCustomRetryAfter
            ? (attr.RetryAfterSeconds > 0 ? attr.RetryAfterSeconds : null)
            : (options.DefaultRetryAfterSeconds is > 0 && kind is PipelineErrorKind.Unavailable or PipelineErrorKind.RateLimited
               ? options.DefaultRetryAfterSeconds
               : null);

         resolved[i] = new ResolvedFeatureGate(attr.FlagKey, attr.Order, attr.DefaultValue, code, kind, retryAfter);
      }

      if (resolved.Length > 1)
      {
         Array.Sort(resolved, static (a, b) =>
         {
            var cmp = a.Order.CompareTo(b.Order);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.FlagKey, b.FlagKey);
         });
      }

      return resolved;
   }
}
