using System.Runtime.CompilerServices;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestAllowAnonStreamHandler : IStreamQueryHandler<TestAllowAnonStreamQuery, int>
{
   public async IAsyncEnumerable<int> HandleAsync(
      TestAllowAnonStreamQuery query,
      PipelineContext context,
      [EnumeratorCancellation] CancellationToken ct)
   {
      for (var i = 1; i <= query.Count; i++)
      {
         yield return i;
         await Task.Yield();
      }
   }
}
