using System.Text.Json.Serialization;
using Beskar.Pipelines.Example.FullStack.Requests;

namespace Beskar.Pipelines.Example.FullStack.Serialization;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ClusterOrderCreatedEvent))]
public sealed partial class ClusterEventJsonContext : JsonSerializerContext;
