using System.Globalization;
using System.Runtime.CompilerServices;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed class AuthorizedStreamHandler : IStreamQueryHandler<AuthorizedStreamQuery, string>
{
   public async IAsyncEnumerable<string> HandleAsync(
      AuthorizedStreamQuery query,
      PipelineContext context,
      [EnumeratorCancellation] CancellationToken ct)
   {
      for (var i = 1; i <= query.Count; i++)
      {
         yield return string.Create(CultureInfo.InvariantCulture, $"{context.UserId}:{i}");
         await Task.Yield();
      }
   }
}
