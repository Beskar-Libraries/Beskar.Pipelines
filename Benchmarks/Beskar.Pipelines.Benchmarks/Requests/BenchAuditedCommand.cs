using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Benchmarks.Requests;

[Audited("bench.order")]
public readonly record struct BenchAuditedCommand(int Value) : ICommand<PipelineResult<int>>;
