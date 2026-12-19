using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Mqtt.Tests.Fixtures;

public sealed record MqttUnregisteredEvent(string Name) : IEvent;
