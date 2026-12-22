using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Beskar.Memory.Owners;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Observability;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Compile-time conditional response caching stage wired only for queries decorated with <see cref="CacheResponseAttribute"/>.
/// </summary>
[PipelineStage(420, RequiresAttribute = typeof(CacheResponseAttribute))]
public sealed class ResponseCacheStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
{
   /// <summary>Response metadata or header written with <c>"HIT"</c> or <c>"MISS"</c>.</summary>
   public const string CacheHeaderName = "X-Cache";

   private readonly IResponseCache _cache;
   private readonly PipelineMetrics? _metrics;

   /// <summary>Initializes a new <see cref="ResponseCacheStage{TRequest, TResponse}"/>.</summary>
   public ResponseCacheStage(IResponseCache cache, PipelineMetrics? metrics = null)
   {
      ArgumentNullException.ThrowIfNull(cache);

      _cache = cache;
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
      var policy = context.ResponseCachePolicy;

      if (policy is null)
      {
         return next.InvokeAsync(request, context, ct);
      }

      var cacheKey = BuildCacheKey(request, context, policy);

      if (_cache.TryGet<TResponse>(cacheKey, out var cached))
      {
         _metrics?.RecordCacheHit();
         context.Transport.SetResponseMetadata(CacheHeaderName, "HIT");
         return ValueTask.FromResult(cached);
      }

      var ttl = TimeSpan.FromSeconds(policy.TtlSeconds);
      var pending = next.InvokeAsync(request, context, ct);

      if (pending.IsCompletedSuccessfully)
      {
         var response = pending.Result;
         StoreIfSuccessful(cacheKey, response, ttl);
         context.Transport.SetResponseMetadata(CacheHeaderName, "MISS");
         return new ValueTask<TResponse>(response);
      }

      return AwaitAndStoreAsync(cacheKey, ttl, context, pending);
   }

   private async ValueTask<TResponse> AwaitAndStoreAsync(
      string cacheKey,
      TimeSpan ttl,
      PipelineContext context,
      ValueTask<TResponse> pending)
   {
      var response = await pending.ConfigureAwait(false);
      StoreIfSuccessful(cacheKey, response, ttl);
      context.Transport.SetResponseMetadata(CacheHeaderName, "MISS");
      return response;
   }

   private void StoreIfSuccessful(string cacheKey, TResponse response, TimeSpan ttl)
   {
      if (response is IPipelineResultInspectable inspectable && inspectable.TryGetError(out _))
      {
         return;
      }

      _cache.Set(cacheKey, response, ttl);
   }

   private static string BuildCacheKey(TRequest request, PipelineContext context, ResponseCachePolicy policy)
   {
      var rawReqKey = request is ICacheKeyable keyable
         ? (keyable.GetCacheKey() ?? string.Empty)
         : (request?.ToString() ?? string.Empty);

      var reqKey = rawReqKey.Length > 256 ? HashLongKey(rawReqKey) : rawReqKey;

      var langPart = policy.VaryByLanguage ? context.Language : "*";
      var userPart = policy.VaryByPrincipal
         ? (context.IsAuthenticated ? context.Principal.PartitionKey : "anon")
         : "*";

      var langFlag = policy.VaryByLanguage ? '1' : '0';
      var userFlag = policy.VaryByPrincipal ? '1' : '0';

      return string.Create(
         CultureInfo.InvariantCulture,
         $"{policy.ScopePrefix.Length}:{policy.ScopePrefix}|{langFlag}:{langPart.Length}:{langPart}|{userFlag}:{userPart.Length}:{userPart}|{reqKey.Length}:{reqKey}");
   }

   private static string HashLongKey(string raw)
   {
      var maxByteCount = Encoding.UTF8.GetMaxByteCount(raw.Length);
      Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];

      using var owner = SpanOwner<byte>.Allocate(maxByteCount);
      var written = Encoding.UTF8.GetBytes(raw.AsSpan(), owner.Span);
      SHA256.HashData(owner.Span[..written], hash);

      return string.Concat("sha256:", Convert.ToHexStringLower(hash));
   }
}
