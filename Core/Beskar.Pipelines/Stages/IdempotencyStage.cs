using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Beskar.Memory.Owners;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Dispatch;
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

   /// <summary>Maximum allowed length for an <c>Idempotency-Key</c> value.</summary>
   public const int MaxKeyLength = 256;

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

      var trimmedKey = rawKey.AsSpan().Trim();

      if (!IsValidIdempotencyKey(trimmedKey))
      {
         _metrics?.RecordValidationFailure();
         var msg = _localizer.GetString(context.Language, "idempotency.invalid_key");
         return ValueTask.FromResult(TResponse.FromError(PipelineError.Validation("idempotency.invalid_key", msg)));
      }

      var owner = ResolveOwnerPartition(context);
      var scopedKey = string.Create(
         CultureInfo.InvariantCulture,
         $"{policy.ScopePrefix.Length}:{policy.ScopePrefix}|{owner.Length}:{owner}|{trimmedKey.Length}:{trimmedKey}");
      var ttl = TimeSpan.FromSeconds(policy.TtlSeconds);
      var fingerprint = ComputePayloadFingerprint(request, policy);
      var status = _store.TryAcquire<TResponse>(scopedKey, ttl, fingerprint, out var leaseToken, out var cached);

      if (status == IdempotencyAcquireResult.Replayed)
      {
         _metrics?.RecordIdempotentReplay();
         context.SetItem(PipelineContextHelper.IdempotencyReplayedItemKey, true);
         context.Transport.SetResponseMetadata(ReplayHeaderName, "true");
         return ValueTask.FromResult(cached!);
      }

      if (status == IdempotencyAcquireResult.PayloadMismatch)
      {
         var msg = _localizer.GetString(context.Language, "idempotency.payload_mismatch");
         return ValueTask.FromResult(TResponse.FromError(PipelineError.Conflict("idempotency.payload_mismatch", msg)));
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
         _store.Abandon(scopedKey, leaseToken);
         throw;
      }

      if (pending.IsCompletedSuccessfully)
      {
         var response = pending.Result;
         CommitOrAbandon(scopedKey, leaseToken, response, ttl);
         return new ValueTask<TResponse>(response);
      }

      return AwaitAndCommitAsync(scopedKey, leaseToken, ttl, pending);
   }

   private async ValueTask<TResponse> AwaitAndCommitAsync(
      string scopedKey,
      long leaseToken,
      TimeSpan ttl,
      ValueTask<TResponse> pending)
   {
      try
      {
         var response = await pending.ConfigureAwait(false);
         CommitOrAbandon(scopedKey, leaseToken, response, ttl);
         return response;
      }
      catch
      {
         _store.Abandon(scopedKey, leaseToken);
         throw;
      }
   }

   private void CommitOrAbandon(string scopedKey, long leaseToken, TResponse response, TimeSpan ttl)
   {
      if (response is IPipelineResultInspectable inspectable
         && inspectable.TryGetError(out var error)
         && error.Kind is PipelineErrorKind.Unavailable or PipelineErrorKind.Unexpected or PipelineErrorKind.RateLimited)
      {
         _store.Abandon(scopedKey, leaseToken);
         return;
      }

      _store.Complete(scopedKey, leaseToken, response, ttl);
   }

   private static string? ComputePayloadFingerprint(TRequest request, IdempotencyPolicy policy)
   {
      string? raw = null;

      if (request is ICacheKeyable keyable)
      {
         raw = keyable.GetCacheKey() ?? string.Empty;
      }
      else if (policy.ValidatePayload)
      {
         raw = request?.ToString() ?? string.Empty;
      }

      if (raw is null)
      {
         return null;
      }

      var maxByteCount = Encoding.UTF8.GetMaxByteCount(raw.Length);
      Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];

      if (maxByteCount <= 256)
      {
         Span<byte> stackBuf = stackalloc byte[maxByteCount];
         var written = Encoding.UTF8.GetBytes(raw.AsSpan(), stackBuf);
         SHA256.HashData(stackBuf[..written], hash);
      }
      else
      {
         using var owner = SpanOwner<byte>.Allocate(maxByteCount);
         var written = Encoding.UTF8.GetBytes(raw.AsSpan(), owner.Span);
         SHA256.HashData(owner.Span[..written], hash);
      }

      return Convert.ToHexStringLower(hash);
   }

   private static string ResolveOwnerPartition(PipelineContext context)
   {
      if (context.IsAuthenticated)
      {
         return context.Principal.PartitionKey;
      }

      var remote = context.Transport.RemoteAddress;

      return string.IsNullOrWhiteSpace(remote)
         ? "anon"
         : string.Concat("ip:", remote.Trim());
   }

   private static bool IsValidIdempotencyKey(ReadOnlySpan<char> key)
   {
      if (key.IsEmpty || key.Length > MaxKeyLength)
      {
         return false;
      }

      for (var i = 0; i < key.Length; i++)
      {
         var ch = key[i];

         if (ch is < '\x21' or > '\x7E')
         {
            return false;
         }
      }

      return true;
   }
}
