using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;

namespace Beskar.Pipelines.Benchmarks.Requests;

[FeatureGate("bench.killed")]
public readonly record struct BenchFeatureKilledQuery(int Value) : IQuery<PipelineResult<int>>;
