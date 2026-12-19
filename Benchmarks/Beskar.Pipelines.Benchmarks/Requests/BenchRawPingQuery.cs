using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Benchmarks.Requests;

[RawPipeline]
public readonly record struct BenchRawPingQuery(int Id) : IQuery<int>;
