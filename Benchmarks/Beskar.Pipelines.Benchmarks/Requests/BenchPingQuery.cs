using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Benchmarks.Requests;

public readonly record struct BenchPingQuery(int Id) : IQuery<int>;
