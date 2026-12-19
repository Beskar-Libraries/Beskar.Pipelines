using System.Globalization;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.AspNetCore.Stages;

[PipelineStage(30)]
public sealed class ServerTimingStage<TRequest, TResponse>(TimeProvider clock) : IPipelineStage<TRequest, TResponse>
{
   public async ValueTask<TResponse> ExecuteAsync<TNext>(
      TRequest request,
      PipelineContext context,
      TNext next,
      CancellationToken ct)
      where TNext : struct, IPipelineNext<TRequest, TResponse>
   {
      var start = clock.GetTimestamp();
      var response = await next.InvokeAsync(request, context, ct).ConfigureAwait(false);
      var elapsedMs = clock.GetElapsedTime(start).TotalMilliseconds;

      context.Transport.SetResponseMetadata(
         "Server-Timing",
         string.Create(CultureInfo.InvariantCulture, $"pipeline;dur={elapsedMs:F3}"));

      return response;
   }
}
