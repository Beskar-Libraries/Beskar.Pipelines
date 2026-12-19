using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Example.MultiAssembly.Host.Requests;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Example.MultiAssembly.Host.Handlers;

[PipelineHandler(ServiceLifetime.Singleton)]
internal sealed class HostStatusHandler : IQueryHandler<HostStatusQuery, string>
{
   public ValueTask<string> HandleAsync(HostStatusQuery query, PipelineContext context, CancellationToken ct)
      => ValueTask.FromResult("host-healthy");
}
