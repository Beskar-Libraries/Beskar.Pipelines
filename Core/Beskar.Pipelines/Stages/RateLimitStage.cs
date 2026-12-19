using System.Globalization;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Observability;

namespace Beskar.Pipelines.Stages;

/// <summary>
/// Compile-time conditional rate-limiting stage wired only for requests decorated with <see cref="RateLimitAttribute"/>.
/// </summary>
[PipelineStage(400, RequiresAttribute = typeof(RateLimitAttribute))]
public sealed class RateLimitStage<TRequest, TResponse> : IPipelineStage<TRequest, TResponse>
   where TResponse : IPipelineFailureFactory<TResponse>
{
   private static readonly string[] CachedSmallIntegers = CreateSmallIntegerCache(1024);

   private readonly IRateLimiter _rateLimiter;
   private readonly IPipelineLocalizer _localizer;
   private readonly PipelineMetrics? _metrics;

   /// <summary>Initializes a new <see cref="RateLimitStage{TRequest, TResponse}"/>.</summary>
   public RateLimitStage(
      IRateLimiter rateLimiter,
      IPipelineLocalizer localizer,
      PipelineMetrics? metrics = null)
   {
      ArgumentNullException.ThrowIfNull(rateLimiter);
      ArgumentNullException.ThrowIfNull(localizer);

      _rateLimiter = rateLimiter;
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
      var policy = context.RateLimitPolicy;

      if (policy is null)
      {
         return next.InvokeAsync(request, context, ct);
      }

      var partition = ResolvePartitionKey(context, policy);
      var allowed = _rateLimiter.TryAcquire(
         policy.Bucket,
         partition,
         policy.Permits,
         policy.WindowSeconds,
         out var remaining,
         out var retryAfterSeconds);

      context.Transport.SetResponseMetadata("X-RateLimit-Limit", policy.PermitsText);
      context.Transport.SetResponseMetadata("X-RateLimit-Remaining", FormatInt(remaining));

      if (!allowed)
      {
         _metrics?.RecordRateLimitHit();
         context.Transport.SetResponseMetadata("Retry-After", FormatInt(retryAfterSeconds));
         var msg = _localizer.GetString(context.Language, "ratelimit.exceeded");
         return ValueTask.FromResult(TResponse.FromError(PipelineError.RateLimited("ratelimit.exceeded", msg, retryAfterSeconds)));
      }

      return next.InvokeAsync(request, context, ct);
   }

   private static string ResolvePartitionKey(PipelineContext context, RateLimitPolicy policy)
   {
      if (policy.PartitionByPrincipal && context.IsAuthenticated)
      {
         return context.Principal.PartitionKey;
      }

      var remote = context.Transport.RemoteAddress;

      return string.IsNullOrWhiteSpace(remote)
         ? "anon"
         : string.Concat("ip:", remote.Trim());
   }

   private static string FormatInt(int value)
      => (uint)value < (uint)CachedSmallIntegers.Length
         ? CachedSmallIntegers[value]
         : value.ToString(CultureInfo.InvariantCulture);

   private static string[] CreateSmallIntegerCache(int maxInclusive)
   {
      var arr = new string[maxInclusive + 1];

      for (var i = 0; i < arr.Length; i++)
      {
         arr[i] = i.ToString(CultureInfo.InvariantCulture);
      }

      return arr;
   }
}
