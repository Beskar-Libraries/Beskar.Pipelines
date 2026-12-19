using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Mqtt.Tests.Fixtures;

[DistributedEvent("orders/created")]
public sealed record MqttTestEvent(string OrderId, decimal Amount) : IEvent;
