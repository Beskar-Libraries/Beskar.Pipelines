using Beskar.Audit.Contracts.Interfaces;
using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Audit.Enums;
using Beskar.Pipelines.Audit.Internal;
using Beskar.Pipelines.Audit.Models;
using Beskar.Pipelines.Audit.Options;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Dispatch;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Audit.Stages;

/// <summary>
/// Compile-time conditional compliance stage running ahead of <c>AuthorizationStage</c> (order 290) to record
/// <c>Unauthorized</c> (<c>401</c>) and <c>Forbidden</c> (<c>403</c>) denials on <see cref="AuditedAttribute"/> requests.
/// </summary>
[PipelineStage(290, RequiresAttribute = typeof(AuditedAttribute))]
public sealed class AuditAuthorizationStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
{
   private readonly IAuditRecorder? _directRecorder;
   private readonly IServiceScopeFactory? _scopeFactory;
   private readonly PipelineAuditOptions _options;
   private readonly TimeProvider _timeProvider;
   private readonly AuditStageMetadata _metadata;

   /// <summary>Initializes an <see cref="AuditAuthorizationStage{TRequest, TResponse}"/>.</summary>
   public AuditAuthorizationStage(
      IServiceScopeFactory scopeFactory,
      PipelineAuditOptions? options = null,
      TimeProvider? timeProvider = null)
   {
      ArgumentNullException.ThrowIfNull(scopeFactory);

      _options = options ?? new PipelineAuditOptions();
      _directRecorder = _options.DirectRecorder;
      _scopeFactory = _directRecorder is null ? scopeFactory : null;
      _timeProvider = timeProvider ?? TimeProvider.System;
      _metadata = AuditStageRecorder.ResolveMetadata(
         AuditTypeMetadataCache<TRequest>.Attribute,
         AuditTypeMetadataCache<TRequest>.DefaultEventCode,
         _options);
   }

   /// <inheritdoc />
   public ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      if (!_options.RecordAuthorizationFailures || !_metadata.RecordFailures)
      {
         return next.InvokeAsync(request, context, ct);
      }

      var startTimestamp = _timeProvider.GetTimestamp();
      var initialPrincipal = context.Principal;
      var hadPriorAuthFailure = context.TryGetItem<bool>(AuditStageRecorder.AuthFailureRecordedKey, out var priorAuthFailure);
      var hadPriorReplay = context.TryGetItem<bool>(PipelineContextHelper.IdempotencyReplayedItemKey, out var priorReplay);

      if (hadPriorAuthFailure && priorAuthFailure)
      {
         context.SetItem(AuditStageRecorder.AuthFailureRecordedKey, false);
      }

      if (hadPriorReplay && priorReplay)
      {
         context.SetItem(PipelineContextHelper.IdempotencyReplayedItemKey, false);
      }

      ValueTask<TResponse> pending;

      try
      {
         pending = next.InvokeAsync(request, context, ct);
      }
      catch
      {
         RestoreFlags(context, hadPriorAuthFailure, priorAuthFailure, hadPriorReplay, priorReplay);
         throw;
      }

      if (pending.IsCompletedSuccessfully)
      {
         var response = pending.Result;
         var shouldRecord = IsUnrecordedAuthDenial(response, context, out var error);
         var effectivePrincipal = context.IsAuthenticated ? context.Principal : initialPrincipal;
         RestoreFlags(context, hadPriorAuthFailure, priorAuthFailure, hadPriorReplay, priorReplay);

         if (!shouldRecord)
         {
            return new ValueTask<TResponse>(response);
         }

         return RecordDenialAndReturnAsync(request, context, response, error, startTimestamp, effectivePrincipal, ct);
      }

      return AwaitAndRecordIfDeniedAsync(
         request,
         context,
         pending,
         startTimestamp,
         initialPrincipal,
         hadPriorAuthFailure,
         priorAuthFailure,
         hadPriorReplay,
         priorReplay,
         ct);
   }

   private async ValueTask<TResponse> AwaitAndRecordIfDeniedAsync(
      TRequest request,
      PipelineContext context,
      ValueTask<TResponse> pending,
      long startTimestamp,
      PipelinePrincipal initialPrincipal,
      bool hadPriorAuthFailure,
      bool priorAuthFailure,
      bool hadPriorReplay,
      bool priorReplay,
      CancellationToken ct)
   {
      TResponse response;
      bool shouldRecord;
      PipelineError error;
      PipelinePrincipal effectivePrincipal;

      try
      {
         response = await pending.ConfigureAwait(false);
         shouldRecord = IsUnrecordedAuthDenial(response, context, out error);
         effectivePrincipal = context.IsAuthenticated ? context.Principal : initialPrincipal;
      }
      finally
      {
         RestoreFlags(context, hadPriorAuthFailure, priorAuthFailure, hadPriorReplay, priorReplay);
      }

      if (shouldRecord)
      {
         var durationMs = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;

         await AuditStageRecorder.RecordExecutionAsync(
            request,
            AuditTypeMetadataCache<TRequest>.RequestTypeName,
            _metadata,
            _options,
            _directRecorder,
            _scopeFactory,
            _timeProvider,
            context,
            PipelineAuditOutcome.Failed,
            _options.AuthorizationFailureSeverity,
            durationMs,
            error,
            exception: null,
            ct,
            effectivePrincipal: effectivePrincipal,
            allowAmbientRecorder: true).ConfigureAwait(false);
      }

      return response;
   }

   private async ValueTask<TResponse> RecordDenialAndReturnAsync(
      TRequest request,
      PipelineContext context,
      TResponse response,
      PipelineError error,
      long startTimestamp,
      PipelinePrincipal effectivePrincipal,
      CancellationToken ct)
   {
      var durationMs = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;

      await AuditStageRecorder.RecordExecutionAsync(
         request,
         AuditTypeMetadataCache<TRequest>.RequestTypeName,
         _metadata,
         _options,
         _directRecorder,
         _scopeFactory,
         _timeProvider,
         context,
         PipelineAuditOutcome.Failed,
         _options.AuthorizationFailureSeverity,
         durationMs,
         error,
         exception: null,
         ct,
         effectivePrincipal: effectivePrincipal,
         allowAmbientRecorder: true).ConfigureAwait(false);

      return response;
   }

   private static void RestoreFlags(
      PipelineContext context,
      bool hadPriorAuthFailure,
      bool priorAuthFailure,
      bool hadPriorReplay,
      bool priorReplay)
   {
      if (hadPriorAuthFailure)
      {
         context.SetItem(AuditStageRecorder.AuthFailureRecordedKey, priorAuthFailure);
      }
      else if (context.TryGetItem<bool>(AuditStageRecorder.AuthFailureRecordedKey, out var currentAuth) && currentAuth)
      {
         context.SetItem(AuditStageRecorder.AuthFailureRecordedKey, false);
      }

      if (hadPriorReplay)
      {
         context.SetItem(PipelineContextHelper.IdempotencyReplayedItemKey, priorReplay);
      }
      else if (context.TryGetItem<bool>(PipelineContextHelper.IdempotencyReplayedItemKey, out var currentReplay) && currentReplay)
      {
         context.SetItem(PipelineContextHelper.IdempotencyReplayedItemKey, false);
      }
   }

   private static bool IsUnrecordedAuthDenial(TResponse response, PipelineContext context, out PipelineError error)
   {
      if (response is IPipelineResultInspectable inspectable
         && inspectable.TryGetError(out error)
         && error.Kind is PipelineErrorKind.Unauthorized or PipelineErrorKind.Forbidden
         && !(context.TryGetItem<bool>(AuditStageRecorder.AuthFailureRecordedKey, out var recorded) && recorded)
         && !(context.TryGetItem<bool>(PipelineContextHelper.IdempotencyReplayedItemKey, out var replayed) && replayed))
      {
         return true;
      }

      error = default;
      return false;
   }
}
