using Beskar.Pipelines.Contracts.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.DependencyInjection;

internal sealed class PipelineBuilder(IServiceCollection services) : IPipelineBuilder
{
   public IServiceCollection Services { get; } = services;
}
