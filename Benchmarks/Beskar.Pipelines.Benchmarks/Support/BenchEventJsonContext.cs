using System.Text.Json.Serialization;
using Beskar.Pipelines.Benchmarks.Requests;

namespace Beskar.Pipelines.Benchmarks.Support;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BenchDistributedOrderEvent))]
public sealed partial class BenchEventJsonContext : JsonSerializerContext;
