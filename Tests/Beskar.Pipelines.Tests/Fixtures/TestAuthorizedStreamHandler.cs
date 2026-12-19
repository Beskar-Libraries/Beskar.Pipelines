using System.Globalization;
using System.Runtime.CompilerServices;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class TestAuthorizedStreamHandler : IStreamQueryHandler<TestAuthorizedStreamQuery, string>
{
   public async IAsyncEnumerable<string> HandleAsync(
      TestAuthorizedStreamQuery query,
      PipelineContext context,
      [EnumeratorCancellation] CancellationToken ct)
   {
      for (var i = 1; i <= query.Count; i++)
      {
         ct.ThrowIfCancellationRequested();
         yield return string.Create(CultureInfo.InvariantCulture, $"{context.UserId}:{i}:{context.RequestServices is not null}");
         await Task.Yield();
      }
   }
}
