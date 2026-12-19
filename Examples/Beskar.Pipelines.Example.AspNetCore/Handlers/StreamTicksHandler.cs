using System.Runtime.CompilerServices;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.AspNetCore.Requests;

namespace Beskar.Pipelines.Example.AspNetCore.Handlers;

public sealed class StreamTicksHandler : IStreamQueryHandler<StreamTicksQuery, LiveTickItem>
{
   public async IAsyncEnumerable<LiveTickItem> HandleAsync(
      StreamTicksQuery query,
      PipelineContext context,
      [EnumeratorCancellation] CancellationToken ct)
   {
      var clamped = Math.Clamp(query.Count, 1, 20);

      for (var i = 1; i <= clamped; i++)
      {
         ct.ThrowIfCancellationRequested();
         await Task.Yield();
         yield return new LiveTickItem(i, context.Language);
      }
   }
}
