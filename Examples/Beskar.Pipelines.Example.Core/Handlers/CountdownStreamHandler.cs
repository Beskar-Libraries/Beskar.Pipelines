using System.Globalization;
using System.Runtime.CompilerServices;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.Core.Requests;

namespace Beskar.Pipelines.Example.Core.Handlers;

public sealed class CountdownStreamHandler : IStreamQueryHandler<CountdownStreamQuery, string>
{
   public async IAsyncEnumerable<string> HandleAsync(
      CountdownStreamQuery query,
      PipelineContext context,
      [EnumeratorCancellation] CancellationToken ct)
   {
      for (var i = query.Count; i >= 1; i--)
      {
         ct.ThrowIfCancellationRequested();
         await Task.Yield();
         yield return string.Create(CultureInfo.InvariantCulture, $"T-{i} ({context.Language})");
      }
   }
}
