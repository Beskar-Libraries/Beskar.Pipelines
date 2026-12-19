using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Benchmarks.Requests;

[DistributedEvent("bench/order")]
public sealed record BenchDistributedOrderEvent(int OrderId, decimal Amount) : IEvent;
