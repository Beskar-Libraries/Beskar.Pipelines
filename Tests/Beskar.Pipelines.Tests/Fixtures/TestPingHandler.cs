using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Fixtures;

[PipelineHandler(ServiceLifetime.Singleton)]
public sealed class TestPingHandler : IQueryHandler<TestPingQuery, int>
{
   public ValueTask<int> HandleAsync(TestPingQuery query, PipelineContext context, CancellationToken ct)
      => ValueTask.FromResult(query.Value + 1);
}
