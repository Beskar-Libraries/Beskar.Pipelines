using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Observability;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Compile-time conditional idempotency stage deduplicating retries keyed by <c>Idempotency-Key</c> transport metadata.
/// </summary>
[PipelineStage(450, RequiresAttribute = typeof(IdempotentAttribute))]
public sealed class IdempotencyStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
   where TResponse : IPipelineFailureFactory<TResponse>
{
   /// <summary>Metadata or header key carrying the client idempotency key.</summary>
   public const string HeaderName = "Idempotency-Key";

   /// <summary>Response metadata or header written when a cached response is replayed.</summary>
   public const string ReplayHeaderName = "X-Idempotent-Replay";

   private readonly IIdempotencyStore _store;
   private readonly IPipelineLocalizer _localizer;
   private readonly PipelineMetrics? _metrics;

   /// <summary>Initializes a new <see cref="IdempotencyStage{TRequest, TResponse}"/>.</summary>
   public IdempotencyStage(
      IIdempotencyStore store,
      IPipelineLocalizer localizer,
      PipelineMetrics? metrics = null)
   {
      ArgumentNullException.ThrowIfNull(store);
      ArgumentNullException.ThrowIfNull(localizer);

      _store = store;
      _localizer = localizer;
      _metrics = metrics;
   }

   /// <inheritdoc />
   public ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      var policy = context.IdempotencyPolicy;

      if (policy is null)
      {
         return next.InvokeAsync(request, context, ct);
      }

      if (!context.Transport.TryGetMetadata(HeaderName, out var rawKey) || string.IsNullOrWhiteSpace(rawKey))
      {
         if (policy.RequireKey)
         {
            _metrics?.RecordValidationFailure();
            var msg = _localizer.GetString(context.Language, "idempotency.key_required");
            return ValueTask.FromResult(TResponse.FromError(PipelineError.Validation("idempotency.key_required", msg)));
         }

         return next.InvokeAsync(request, context, ct);
      }

      var owner = context.IsAuthenticated
         ? context.Principal.PartitionKey
         : (context.Transport.RemoteAddress ?? "anonymous");

      var scopedKey = string.Concat(policy.ScopePrefix, ":", owner, ":", rawKey.Trim());
      var ttl = TimeSpan.FromSeconds(policy.TtlSeconds);
      var status = _store.TryAcquire<TResponse>(scopedKey, ttl, out var cached);

      if (status == IdempotencyAcquireResult.Replayed)
      {
         _metrics?.RecordIdempotentReplay();
         context.Transport.SetResponseMetadata(ReplayHeaderName, "true");
         return ValueTask.FromResult(cached!);
      }

      if (status == IdempotencyAcquireResult.InProgress)
      {
         var msg = _localizer.GetString(context.Language, "idempotency.in_progress");
         return ValueTask.FromResult(TResponse.FromError(PipelineError.Conflict("idempotency.in_progress", msg)));
      }

      ValueTask<TResponse> pending;

      try
      {
         pending = next.InvokeAsync(request, context, ct);
      }
      catch
      {
         _store.Abandon(scopedKey);
         throw;
      }

      if (pending.IsCompletedSuccessfully)
      {
         var response = pending.Result;
         CommitOrAbandon(scopedKey, response, ttl);
         return new ValueTask<TResponse>(response);
      }

      return AwaitAndCommitAsync(scopedKey, ttl, pending);
   }

   private async ValueTask<TResponse> AwaitAndCommitAsync(
      string scopedKey,
      TimeSpan ttl,
      ValueTask<TResponse> pending)
   {
      try
      {
         var response = await pending.ConfigureAwait(false);
         CommitOrAbandon(scopedKey, response, ttl);
         return response;
      }
      catch
      {
         _store.Abandon(scopedKey);
         throw;
      }
   }

   private void CommitOrAbandon(string scopedKey, TResponse response, TimeSpan ttl)
   {
      if (response is IPipelineResultInspectable inspectable
         && inspectable.TryGetError(out var error)
         && (error.Kind == PipelineErrorKind.Unavailable || error.Kind == PipelineErrorKind.Unexpected))
      {
         _store.Abandon(scopedKey);
         return;
      }

      _store.Complete(scopedKey, response, ttl);
   }
}
