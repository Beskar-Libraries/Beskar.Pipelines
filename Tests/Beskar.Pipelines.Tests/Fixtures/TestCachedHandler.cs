using System.Globalization;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestCachedHandler : IQueryHandler<TestCachedQuery, PipelineResult<string>>
{
   private int _calls;

   public ValueTask<PipelineResult<string>> HandleAsync(
      TestCachedQuery query,
      PipelineContext context,
      CancellationToken ct)
   {
      var count = Interlocked.Increment(ref _calls);
      return ValueTask.FromResult(PipelineResult<string>.Ok(
         string.Create(CultureInfo.InvariantCulture, $"{query.Id}:{context.UserId}:{context.Language}:{count}")));
   }
}
