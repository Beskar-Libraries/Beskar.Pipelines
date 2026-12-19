using System.Text.Json.Serialization;
using Beskar.Pipelines.Example.AspNetCore.Requests;

namespace Beskar.Pipelines.Example.AspNetCore.Serialization;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PingResponse))]
[JsonSerializable(typeof(LoginCommand))]
[JsonSerializable(typeof(LoginResponse))]
[JsonSerializable(typeof(ProfileResponse))]
[JsonSerializable(typeof(CreateOrderCommand))]
[JsonSerializable(typeof(OrderCreatedResponse))]
[JsonSerializable(typeof(ArtifactReceipt))]
[JsonSerializable(typeof(LiveTickItem))]
public sealed partial class ExampleJsonContext : JsonSerializerContext;
