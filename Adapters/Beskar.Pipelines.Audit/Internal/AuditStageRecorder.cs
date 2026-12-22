using System.Globalization;
using Beskar.Audit.Context;
using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.Contracts.Models;
using Beskar.Audit.Contracts.Primitives;
using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Audit.Enums;
using Beskar.Pipelines.Audit.Interfaces;
using Beskar.Pipelines.Audit.Models;
using Beskar.Pipelines.Audit.Options;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Audit.Internal;

internal static class AuditStageRecorder
{
   public const string AuthFailureRecordedKey = "beskar.pipelines.audit.auth_failure_recorded";

   public static AuditStageMetadata ResolveMetadata(
      AuditedAttribute? attr,
      string defaultEventCode,
      PipelineAuditOptions options)
   {
      var eventCode = !string.IsNullOrWhiteSpace(attr?.EventCode) ? attr.EventCode : defaultEventCode;
      var category = !string.IsNullOrWhiteSpace(attr?.Category) ? attr.Category : options.DefaultCategory;
      var scopeTypeOverride = !string.IsNullOrWhiteSpace(attr?.ScopeType) ? attr.ScopeType : null;
      var successSeverity = attr is { HasCustomSeverity: true } ? attr.Severity : options.DefaultSeverity;
      var recordFailures = attr?.RecordFailures ?? true;
      var recordExceptions = attr?.RecordExceptions ?? true;

      return new AuditStageMetadata(
         eventCode,
         category,
         scopeTypeOverride,
         successSeverity,
         recordFailures,
         recordExceptions);
   }

   public static async ValueTask RecordExecutionAsync<TRequest>(
      TRequest request,
      string requestTypeName,
      AuditStageMetadata metadata,
      PipelineAuditOptions options,
      IAuditRecorder? directRecorder,
      IServiceScopeFactory? scopeFactory,
      TimeProvider timeProvider,
      PipelineContext context,
      PipelineAuditOutcome outcome,
      AuditSeverity severity,
      double durationMs,
      PipelineError? error,
      Exception? exception,
      CancellationToken ct,
      PipelinePrincipal? effectivePrincipal = null,
      bool allowAmbientRecorder = true)
   {
      var principal = effectivePrincipal ?? context.Principal;
      var hasTenant = principal.IsAuthenticated && !string.IsNullOrEmpty(principal.TenantId);
      var scopeType = metadata.ScopeTypeOverride ?? (hasTenant ? options.TenantScopeType : options.FallbackScopeType);
      var scopeId = hasTenant ? principal.TenantId! : options.DefaultScopeId;
      var actorId = principal.IsAuthenticated && !string.IsNullOrEmpty(principal.UserId)
         ? principal.UserId
         : options.AnonymousActorId;

      var auditable = request as IAuditableRequest;
      var requestName = string.IsNullOrEmpty(context.RequestName) ? requestTypeName : context.RequestName;
      var auditEvent = new PipelineAuditEventContext(
         metadata.EventCode,
         requestName,
         metadata.Category,
         scopeType,
         scopeId,
         actorId,
         requestTypeName,
         severity,
         outcome,
         durationMs,
         context.CorrelationId,
         error,
         exception,
         context);

      CancellationTokenSource? postCancelCts = null;
      CancellationTokenRegistration postCancelReg = default;

      try
      {
         var customTargetId = auditable?.AuditTargetId;

         if (!string.IsNullOrEmpty(customTargetId) && !string.Equals(customTargetId, requestTypeName, StringComparison.Ordinal))
         {
            auditEvent = auditEvent with { TargetId = customTargetId };
         }

         var message = options.MessageFormatter?.Invoke(auditEvent) ?? FormatDefaultMessage(auditEvent);
         CancellationToken auditCt;

         if (!ct.CanBeCanceled)
         {
            auditCt = CancellationToken.None;
         }
         else if (ct.IsCancellationRequested)
         {
            if (options.PostCancellationWriteTimeout > TimeSpan.Zero)
            {
               postCancelCts = new CancellationTokenSource(options.PostCancellationWriteTimeout, timeProvider);
               auditCt = postCancelCts.Token;
            }
            else
            {
               auditCt = CancellationToken.None;
            }
         }
         else if (options.PostCancellationWriteTimeout > TimeSpan.Zero)
         {
            postCancelCts = new CancellationTokenSource(Timeout.InfiniteTimeSpan, timeProvider);
            postCancelReg = ct.UnsafeRegister(
               static state =>
               {
                  var (cts, timeout) = ((CancellationTokenSource, TimeSpan))state!;

                  try
                  {
                     cts.CancelAfter(timeout);
                  }
                  catch (ObjectDisposedException)
                  {
                     // ignored
                  }
               },
               (postCancelCts, options.PostCancellationWriteTimeout));

            auditCt = postCancelCts.Token;
         }
         else
         {
            auditCt = CancellationToken.None;
         }

         if (directRecorder is not null)
         {
            await WriteRecordAsync(directRecorder, options, auditEvent, principal, auditable, message, auditCt).ConfigureAwait(false);
            return;
         }

         if (allowAmbientRecorder && options.UseAmbientRequestServices && context.RequestServices is not null)
         {
            var ambientRecorder = context.RequestServices.GetService<IAuditRecorder>();

            if (ambientRecorder is not null)
            {
               await WriteRecordAsync(ambientRecorder, options, auditEvent, principal, auditable, message, auditCt).ConfigureAwait(false);
               return;
            }
         }

         await using var scope = scopeFactory!.CreateAsyncScope();
         var recorder = scope.ServiceProvider.GetRequiredService<IAuditRecorder>();
         await WriteRecordAsync(recorder, options, auditEvent, principal, auditable, message, auditCt).ConfigureAwait(false);
      }
      catch (Exception auditEx) when (!options.FailClosed)
      {
         if (options.OnAuditError is { } onAuditError)
         {
            try
            {
               onAuditError(auditEvent, auditEx);
            }
            catch
            {
               // ignored
            }
         }
      }
      finally
      {
         postCancelReg.Dispose();
         postCancelCts?.Dispose();
      }
   }

   public static string DeriveDefaultEventCode(string typeName)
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
            if (i > 0
               && span[i - 1] != '_'
               && (!char.IsUpper(span[i - 1]) || (i + 1 < span.Length && char.IsLower(span[i + 1]))))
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

   private static ValueTask WriteRecordAsync(
      IAuditRecorder recorder,
      PipelineAuditOptions options,
      PipelineAuditEventContext auditEvent,
      PipelinePrincipal principal,
      IAuditableRequest? auditable,
      string message,
      CancellationToken ct)
   {
      var ambientData = new AuditContextData
      {
         ActorId = auditEvent.ActorId,
         CorrelationId = !string.IsNullOrEmpty(auditEvent.CorrelationId) ? auditEvent.CorrelationId : null,
         ClientIp = options.IncludeRemoteAddress && !string.IsNullOrEmpty(auditEvent.PipelineContext.Transport.RemoteAddress)
            ? auditEvent.PipelineContext.Transport.RemoteAddress
            : null,
         Language = !string.IsNullOrEmpty(auditEvent.PipelineContext.Language) ? auditEvent.PipelineContext.Language : null
      };

      var ambientScope = AuditAmbientContext.Push(in ambientData);
      ValueTask<AuditRecord> recordTask;

      try
      {
         recordTask = recorder.RecordRawAsync(
            eventCode: auditEvent.EventCode,
            scopeType: auditEvent.ScopeType,
            scopeId: auditEvent.ScopeId,
            actorId: auditEvent.ActorId,
            targetId: auditEvent.TargetId,
            fields: (ref AuditExtraFieldsWriter fields) => WriteFields(ref fields, options, auditEvent, principal, auditable),
            message: message,
            severity: auditEvent.Severity,
            category: auditEvent.Category,
            ct: ct);
      }
      catch
      {
         ambientScope.Dispose();
         throw;
      }

      if (recordTask.IsCompletedSuccessfully)
      {
         try
         {
            _ = recordTask.Result;
         }
         finally
         {
            ambientScope.Dispose();
         }

         return ValueTask.CompletedTask;
      }

      return AwaitRecordAsync(recordTask, ambientScope);
   }

   private static async ValueTask AwaitRecordAsync(ValueTask<AuditRecord> task, IDisposable ambientScope)
   {
      using (ambientScope)
      {
         _ = await task.ConfigureAwait(false);
      }
   }

   private static void WriteFields(
      ref AuditExtraFieldsWriter fields,
      PipelineAuditOptions options,
      PipelineAuditEventContext auditEvent,
      PipelinePrincipal principal,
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

      if (principal.IsAuthenticated && !string.IsNullOrEmpty(principal.TenantId))
      {
         fields.Add("tenantId", principal.TenantId);
      }

      if (options.IncludeTokenId && principal.IsAuthenticated && !string.IsNullOrEmpty(principal.TokenId))
      {
         fields.Add("tokenId", principal.TokenId);
      }

      if (options.IncludeRemoteAddress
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
}
