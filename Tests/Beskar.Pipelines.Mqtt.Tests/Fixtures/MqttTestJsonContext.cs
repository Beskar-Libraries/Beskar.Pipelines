using System.Text.Json.Serialization;

namespace Beskar.Pipelines.Mqtt.Tests.Fixtures;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MqttTestEvent))]
public sealed partial class MqttTestJsonContext : JsonSerializerContext;
