using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Attributes;

namespace Beskar.Pipelines.Benchmarks.Requests;

[FeatureGate("bench.enabled")]
public readonly record struct BenchFeatureGatedQuery(int Value) : IQuery<PipelineResult<int>>;
