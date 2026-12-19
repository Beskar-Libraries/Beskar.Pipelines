using System.Globalization;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[Idempotent(60, RequireKey = true)]
public sealed record TestKeyableIdempotentCommand(string Account, decimal Amount) : ICommand<PipelineResult<string>>, ICacheKeyable
{
   public string GetCacheKey()
      => string.Create(CultureInfo.InvariantCulture, $"{Account}|{Amount}");
}
