using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Tests.Fixtures;

[DistributedEvent("tests/domain")]
public sealed record TestDomainEvent(int Id) : IEvent;
