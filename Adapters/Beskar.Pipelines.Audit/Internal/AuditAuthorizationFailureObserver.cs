using Beskar.Audit.Contracts.Interfaces;
using Beskar.Pipelines.Audit.Enums;
using Beskar.Pipelines.Audit.Options;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Audit.Internal;

internal sealed class AuditAuthorizationFailureObserver : IPipelineAuthorizationFailureObserver
{
   private readonly IAuditRecorder? _directRecorder;
   private readonly IServiceScopeFactory? _scopeFactory;
   private readonly PipelineAuditOptions _options;
   private readonly TimeProvider _timeProvider;

   public AuditAuthorizationFailureObserver(
      IServiceScopeFactory scopeFactory,
      PipelineAuditOptions? options = null,
      TimeProvider? timeProvider = null)
   {
      ArgumentNullException.ThrowIfNull(scopeFactory);

      _options = options ?? new PipelineAuditOptions();
      _directRecorder = _options.DirectRecorder;
      _scopeFactory = _directRecorder is null ? scopeFactory : null;
      _timeProvider = timeProvider ?? TimeProvider.System;
   }

   public ValueTask OnAuthorizationFailedAsync<TRequest>(
      string requestName,
      PipelineError error,
      PipelineContext context,
      CancellationToken ct)
   {
      if (!_options.RecordAuthorizationFailures)
      {
         return ValueTask.CompletedTask;
      }

      var attr = AuditTypeMetadataCache<TRequest>.Attribute;

      if (attr is null || !attr.RecordFailures)
      {
         return ValueTask.CompletedTask;
      }

      var metadata = AuditStageRecorder.ResolveMetadata(
         attr,
         AuditTypeMetadataCache<TRequest>.DefaultEventCode,
         _options);

      return AuditStageRecorder.RecordExecutionAsync<object?>(
         request: null,
         AuditTypeMetadataCache<TRequest>.RequestTypeName,
         metadata,
         _options,
         _directRecorder,
         _scopeFactory,
         _timeProvider,
         context,
         PipelineAuditOutcome.Failed,
         _options.AuthorizationFailureSeverity,
         durationMs: 0d,
         error,
         exception: null,
         ct);
   }
}
