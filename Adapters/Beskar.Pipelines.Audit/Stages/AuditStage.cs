using System.Globalization;
using System.Reflection;
using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.Contracts.Models;
using Beskar.Audit.Contracts.Primitives;
using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Audit.Enums;
using Beskar.Pipelines.Audit.Interfaces;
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
/// Supports both singleton and scoped <see cref="IAuditRecorder"/> registrations safely under strict DI scope validation.
/// </summary>
[PipelineStage(480, RequiresAttribute = typeof(AuditedAttribute))]
public sealed class AuditStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
{
   private static readonly AuditedAttribute? CachedAttribute = typeof(TRequest).GetCustomAttribute<AuditedAttribute>(inherit: false);
   private static readonly string RequestTypeName = typeof(TRequest).Name;
   private static readonly string DefaultEventCode = DeriveDefaultEventCode(RequestTypeName);

   private readonly IAuditRecorder? _directRecorder;
   private readonly IServiceScopeFactory? _scopeFactory;
   private readonly PipelineAuditOptions _options;
   private readonly TimeProvider _timeProvider;

   private readonly string _eventCode;
   private readonly string _category;
   private readonly string? _scopeTypeOverride;
   private readonly AuditSeverity _successSeverity;
   private readonly bool _recordFailures;
   private readonly bool _recordExceptions;

   /// <summary>Initializes an <see cref="AuditStage{TRequest, TResponse}"/> using DI scope resolution (safe for both singleton and scoped <see cref="IAuditRecorder"/> sinks).</summary>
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

      InitializeMetadata(out _eventCode, out _category, out _scopeTypeOverride, out _successSeverity, out _recordFailures, out _recordExceptions);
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

      InitializeMetadata(out _eventCode, out _category, out _scopeTypeOverride, out _successSeverity, out _recordFailures, out _recordExceptions);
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

      try
      {
         var response = await next.InvokeAsync(request, context, ct).ConfigureAwait(false);
         var durationMs = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;

         if (response is IPipelineResultInspectable inspectable && inspectable.TryGetError(out var error))
         {
            if (_recordFailures)
            {
               await RecordExecutionAsync(
                  request,
                  context,
                  PipelineAuditOutcome.Failed,
                  durationMs,
                  error,
                  exception: null,
                  ct).ConfigureAwait(false);
            }
         }
         else
         {
            await RecordExecutionAsync(
               request,
               context,
               PipelineAuditOutcome.Succeeded,
               durationMs,
               error: null,
               exception: null,
               ct).ConfigureAwait(false);
         }

         return response;
      }
      catch (Exception ex)
      {
         if (_recordExceptions)
         {
            var durationMs = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;

            await RecordExecutionAsync(
               request,
               context,
               PipelineAuditOutcome.Exception,
               durationMs,
               error: null,
               exception: ex,
               ct).ConfigureAwait(false);
         }

         throw;
      }
   }

   private void InitializeMetadata(
      out string eventCode,
      out string category,
      out string? scopeTypeOverride,
      out AuditSeverity successSeverity,
      out bool recordFailures,
      out bool recordExceptions)
   {
      var attr = CachedAttribute;

      eventCode = !string.IsNullOrWhiteSpace(attr?.EventCode) ? attr.EventCode : DefaultEventCode;
      category = !string.IsNullOrWhiteSpace(attr?.Category) ? attr.Category : _options.DefaultCategory;
      scopeTypeOverride = !string.IsNullOrWhiteSpace(attr?.ScopeType) ? attr.ScopeType : null;
      successSeverity = attr is { HasCustomSeverity: true } ? attr.Severity : _options.DefaultSeverity;
      recordFailures = attr?.RecordFailures ?? true;
      recordExceptions = attr?.RecordExceptions ?? true;
   }

   private async ValueTask RecordExecutionAsync(
      TRequest request,
      PipelineContext context,
      PipelineAuditOutcome outcome,
      double durationMs,
      PipelineError? error,
      Exception? exception,
      CancellationToken ct)
   {
      var hasTenant = !string.IsNullOrEmpty(context.Principal.TenantId);
      var scopeType = _scopeTypeOverride ?? (hasTenant ? _options.TenantScopeType : _options.FallbackScopeType);
      var scopeId = hasTenant ? context.Principal.TenantId! : _options.DefaultScopeId;
      var actorId = context.IsAuthenticated && !string.IsNullOrEmpty(context.UserId)
         ? context.UserId
         : _options.AnonymousActorId;

      var auditable = request as IAuditableRequest;
      var targetId = !string.IsNullOrEmpty(auditable?.AuditTargetId)
         ? auditable.AuditTargetId
         : RequestTypeName;

      var severity = outcome switch
      {
         PipelineAuditOutcome.Exception => _options.UnhandledExceptionSeverity,
         PipelineAuditOutcome.Failed => _options.FailureSeverity,
         _ => _successSeverity
      };

      var requestName = string.IsNullOrEmpty(context.RequestName) ? RequestTypeName : context.RequestName;

      var auditEvent = new PipelineAuditEventContext(
         _eventCode,
         requestName,
         _category,
         scopeType,
         scopeId,
         actorId,
         targetId,
         severity,
         outcome,
         durationMs,
         context.CorrelationId,
         error,
         exception,
         context);

      var message = _options.MessageFormatter?.Invoke(auditEvent) ?? FormatDefaultMessage(auditEvent);
      var auditCt = ct.IsCancellationRequested ? CancellationToken.None : ct;

      try
      {
         if (_directRecorder is not null)
         {
            await WriteRecordAsync(_directRecorder, auditEvent, auditable, message, auditCt).ConfigureAwait(false);
            return;
         }

         await using var scope = _scopeFactory!.CreateAsyncScope();
         var recorder = scope.ServiceProvider.GetRequiredService<IAuditRecorder>();
         await WriteRecordAsync(recorder, auditEvent, auditable, message, auditCt).ConfigureAwait(false);
      }
      catch (Exception auditEx) when (!_options.FailClosed)
      {
         _options.OnAuditError?.Invoke(auditEvent, auditEx);
      }
   }

   private ValueTask WriteRecordAsync(
      IAuditRecorder recorder,
      PipelineAuditEventContext auditEvent,
      IAuditableRequest? auditable,
      string message,
      CancellationToken ct)
   {
      var recordTask = recorder.RecordRawAsync(
         eventCode: auditEvent.EventCode,
         scopeType: auditEvent.ScopeType,
         scopeId: auditEvent.ScopeId,
         actorId: auditEvent.ActorId,
         targetId: auditEvent.TargetId,
         fields: (ref AuditExtraFieldsWriter fields) => WriteFields(ref fields, auditEvent, auditable),
         message: message,
         severity: auditEvent.Severity,
         category: auditEvent.Category,
         ct: ct);

      return recordTask.IsCompletedSuccessfully
         ? ValueTask.CompletedTask
         : AwaitRecordAsync(recordTask);
   }

   private static async ValueTask AwaitRecordAsync(ValueTask<AuditRecord> task)
      => await task.ConfigureAwait(false);

   private void WriteFields(
      ref AuditExtraFieldsWriter fields,
      PipelineAuditEventContext auditEvent,
      IAuditableRequest? auditable)
   {
      fields.Add("request", auditEvent.RequestName);
      fields.Add("outcome", FormatOutcome(auditEvent.Outcome));
      fields.Add("durationMs", Math.Round(auditEvent.DurationMilliseconds, 3));
      fields.Add("language", auditEvent.PipelineContext.Language);

      if (!string.IsNullOrEmpty(auditEvent.CorrelationId))
      {
         fields.Add("correlationId", auditEvent.CorrelationId);
      }

      if (!string.IsNullOrEmpty(auditEvent.PipelineContext.Principal.TenantId))
      {
         fields.Add("tenantId", auditEvent.PipelineContext.Principal.TenantId);
      }

      if (_options.IncludeTokenId
         && auditEvent.PipelineContext.IsAuthenticated
         && !string.IsNullOrEmpty(auditEvent.PipelineContext.Principal.TokenId))
      {
         fields.Add("tokenId", auditEvent.PipelineContext.Principal.TokenId);
      }

      if (_options.IncludeRemoteAddress
         && !string.IsNullOrEmpty(auditEvent.PipelineContext.Transport.RemoteAddress))
      {
         fields.Add("remoteAddress", auditEvent.PipelineContext.Transport.RemoteAddress);
      }

      if (auditEvent.Error is { } error)
      {
         fields.Add("errorKind", error.Kind.ToFastString());
         fields.Add("errorCode", error.Code);
      }

      if (auditEvent.Exception is { } ex)
      {
         fields.Add("exceptionType", ex.GetType().Name);
      }

      auditable?.WriteAuditFields(ref fields);
   }

   private static string FormatOutcome(PipelineAuditOutcome outcome)
      => outcome switch
      {
         PipelineAuditOutcome.Succeeded => "succeeded",
         PipelineAuditOutcome.Failed => "failed",
         _ => "exception"
      };

   private static string FormatDefaultMessage(PipelineAuditEventContext e)
      => e.Outcome switch
      {
         PipelineAuditOutcome.Failed when e.Error is { } err => string.Create(
            CultureInfo.InvariantCulture,
            $"{e.RequestName} failed with {err.Kind.ToFastString()} ({err.Code}) in {e.DurationMilliseconds:F2} ms."),

         PipelineAuditOutcome.Exception when e.Exception is { } ex => string.Create(
            CultureInfo.InvariantCulture,
            $"{e.RequestName} threw {ex.GetType().Name} after {e.DurationMilliseconds:F2} ms."),

         _ => string.Create(
            CultureInfo.InvariantCulture,
            $"Executed {e.RequestName} in {e.DurationMilliseconds:F2} ms.")
      };

   private static string DeriveDefaultEventCode(string typeName)
   {
      var span = typeName.AsSpan();
      var backtick = span.IndexOf('`');

      if (backtick >= 0)
      {
         span = span[..backtick];
      }

      if (span.Length > 7 && span.EndsWith("Command", StringComparison.Ordinal))
      {
         span = span[..^7];
      }
      else if (span.Length > 5 && span.EndsWith("Query", StringComparison.Ordinal))
      {
         span = span[..^5];
      }

      var maxLength = span.Length * 2 + 9;
      var buffer = maxLength <= 512 ? stackalloc char[maxLength] : new char[maxLength];
      "pipeline.".CopyTo(buffer);
      var pos = 9;

      for (var i = 0; i < span.Length; i++)
      {
         var c = span[i];

         if (char.IsUpper(c))
         {
            if (i > 0 && (!char.IsUpper(span[i - 1]) || (i + 1 < span.Length && char.IsLower(span[i + 1]))))
            {
               buffer[pos++] = '_';
            }

            buffer[pos++] = char.ToLowerInvariant(c);
         }
         else
         {
            buffer[pos++] = c;
         }
      }

      return new string(buffer[..pos]);
   }
}
