using System.Text.Json.Serialization;

namespace Beskar.Pipelines.Mqtt.Tests.Fixtures;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MqttStructEvent))]
internal sealed partial class MqttStructJsonContext : JsonSerializerContext;
