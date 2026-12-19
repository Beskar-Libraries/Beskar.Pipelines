using System.Runtime.CompilerServices;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed class AspNetStreamHandler : IStreamQueryHandler<AspNetStreamQuery, int>
{
   public async IAsyncEnumerable<int> HandleAsync(
      AspNetStreamQuery query,
      PipelineContext context,
      [EnumeratorCancellation] CancellationToken ct)
   {
      for (var i = 1; i <= query.Count; i++)
      {
         ct.ThrowIfCancellationRequested();
         await Task.Yield();
         yield return i;
      }
   }
}
