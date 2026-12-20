using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestCacheKeyableHandler
   : IQueryHandler<TestCacheKeyableQuery, PipelineResult<int>>
{
   private int _calls;

   public int Calls => Volatile.Read(ref _calls);

   public ValueTask<PipelineResult<int>> HandleAsync(
      TestCacheKeyableQuery query,
      PipelineContext context,
      CancellationToken ct)
   {
      var callNumber = Interlocked.Increment(ref _calls);
      return ValueTask.FromResult(PipelineResult<int>.Ok((query.Id * 100) + callNumber));
   }
}
