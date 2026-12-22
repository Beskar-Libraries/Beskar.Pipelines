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
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Audit.Stages;

/// <summary>
/// Compile-time conditional compliance stage recording <see cref="AuditedAttribute"/> executions into <see cref="IAuditRecorder"/>.
/// Supports singleton, ambient request-scoped, and isolated-scope <see cref="IAuditRecorder"/> resolution safely under strict DI scope validation.
/// </summary>
[PipelineStage(480, RequiresAttribute = typeof(AuditedAttribute))]
public sealed class AuditStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
{
   private readonly IAuditRecorder? _directRecorder;
   private readonly IServiceScopeFactory? _scopeFactory;
   private readonly PipelineAuditOptions _options;
   private readonly TimeProvider _timeProvider;
   private readonly AuditStageMetadata _metadata;

   /// <summary>Initializes an <see cref="AuditStage{TRequest, TResponse}"/> using DI resolution (safe for both singleton and scoped <see cref="IAuditRecorder"/> sinks).</summary>
   public AuditStage(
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

   private AuditStage(
      IAuditRecorder recorder,
      PipelineAuditOptions? options,
      TimeProvider? timeProvider)
   {
      ArgumentNullException.ThrowIfNull(recorder);

      _directRecorder = recorder;
      _options = options ?? new PipelineAuditOptions();
      _timeProvider = timeProvider ?? TimeProvider.System;
      _metadata = AuditStageRecorder.ResolveMetadata(
         AuditTypeMetadataCache<TRequest>.Attribute,
         AuditTypeMetadataCache<TRequest>.DefaultEventCode,
         _options);
   }

   /// <summary>Creates an <see cref="AuditStage{TRequest, TResponse}"/> bound directly to a singleton <see cref="IAuditRecorder"/> instance without DI scope overhead.</summary>
   public static AuditStage<TRequest, TResponse> Create(
      IAuditRecorder recorder,
      PipelineAuditOptions? options = null,
      TimeProvider? timeProvider = null)
      => new(recorder, options, timeProvider);

   /// <inheritdoc />
   public async ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      var startTimestamp = _timeProvider.GetTimestamp();
      var initialPrincipal = context.Principal;
      TResponse response;

      try
      {
         response = await next.InvokeAsync(request, context, ct).ConfigureAwait(false);
      }
      catch (OperationCanceledException oce) when (ct.IsCancellationRequested)
      {
         if (_metadata.RecordExceptions)
         {
            var durationMs = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;
            var severity = _options.CancellationSeverity ?? _options.UnhandledExceptionSeverity;

            try
            {
               await AuditStageRecorder.RecordExecutionAsync(
                  request,
                  AuditTypeMetadataCache<TRequest>.RequestTypeName,
                  _metadata,
                  _options,
                  _directRecorder,
                  _scopeFactory,
                  _timeProvider,
                  context,
                  PipelineAuditOutcome.Exception,
                  severity,
                  durationMs,
                  error: null,
                  exception: oce,
                  ct,
                  effectivePrincipal: context.IsAuthenticated ? context.Principal : initialPrincipal,
                  allowAmbientRecorder: false).ConfigureAwait(false);
            }
            catch (Exception auditEx)
            {
               throw new AggregateException("Audited request was canceled and compliance audit recording also failed.", oce, auditEx);
            }
         }

         throw;
      }
      catch (Exception ex)
      {
         if (_metadata.RecordExceptions)
         {
            var durationMs = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;

            try
            {
               await AuditStageRecorder.RecordExecutionAsync(
                  request,
                  AuditTypeMetadataCache<TRequest>.RequestTypeName,
                  _metadata,
                  _options,
                  _directRecorder,
                  _scopeFactory,
                  _timeProvider,
                  context,
                  PipelineAuditOutcome.Exception,
                  _options.UnhandledExceptionSeverity,
                  durationMs,
                  error: null,
                  exception: ex,
                  ct,
                  effectivePrincipal: context.IsAuthenticated ? context.Principal : initialPrincipal,
                  allowAmbientRecorder: false).ConfigureAwait(false);
            }
            catch (Exception auditEx)
            {
               throw new AggregateException("Audited handler threw an exception and compliance audit recording also failed.", ex, auditEx);
            }
         }

         throw;
      }

      var completedDurationMs = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;

      if (response is IPipelineResultInspectable inspectable && inspectable.TryGetError(out var error))
      {
         if (_metadata.RecordFailures)
         {
            if (error.Kind is PipelineErrorKind.Unauthorized or PipelineErrorKind.Forbidden)
            {
               context.SetItem(AuditStageRecorder.AuthFailureRecordedKey, true);
            }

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
               _options.FailureSeverity,
               completedDurationMs,
               error,
               exception: null,
               ct,
               effectivePrincipal: context.IsAuthenticated ? context.Principal : initialPrincipal,
               allowAmbientRecorder: false).ConfigureAwait(false);
         }
      }
      else
      {
         await AuditStageRecorder.RecordExecutionAsync(
            request,
            AuditTypeMetadataCache<TRequest>.RequestTypeName,
            _metadata,
            _options,
            _directRecorder,
            _scopeFactory,
            _timeProvider,
            context,
            PipelineAuditOutcome.Succeeded,
            _metadata.SuccessSeverity,
            completedDurationMs,
            error: null,
            exception: null,
            ct,
            effectivePrincipal: context.IsAuthenticated ? context.Principal : initialPrincipal,
            allowAmbientRecorder: true).ConfigureAwait(false);
      }

      return response;
   }
}
