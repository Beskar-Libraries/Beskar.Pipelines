using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Mqtt.Tests.Fixtures;

public readonly record struct MqttStructEvent(int Value) : IEvent;
