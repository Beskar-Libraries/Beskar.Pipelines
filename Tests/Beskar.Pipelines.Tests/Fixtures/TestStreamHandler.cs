using System.Runtime.CompilerServices;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestStreamHandler : IStreamQueryHandler<TestStreamQuery, int>
{
   public async IAsyncEnumerable<int> HandleAsync(
      TestStreamQuery query,
      PipelineContext context,
      [EnumeratorCancellation] CancellationToken ct)
   {
      for (var i = 1; i <= query.Count; i++)
      {
         ct.ThrowIfCancellationRequested();
         await Task.Yield();
         yield return i * 10;
      }
   }
}
