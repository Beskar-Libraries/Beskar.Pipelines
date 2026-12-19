using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Benchmarks.Requests;

[Idempotent(3600, RequireKey = true)]
public readonly record struct BenchIdempotentCommand(int Value) : ICommand<PipelineResult<int>>;
