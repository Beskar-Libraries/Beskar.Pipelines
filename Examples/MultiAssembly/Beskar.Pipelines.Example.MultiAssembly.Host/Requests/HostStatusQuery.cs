using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Example.MultiAssembly.Host.Requests;

[RawPipeline]
public sealed record HostStatusQuery : IQuery<string>;
