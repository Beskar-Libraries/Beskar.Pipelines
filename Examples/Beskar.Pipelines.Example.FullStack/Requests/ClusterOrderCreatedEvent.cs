using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Example.FullStack.Requests;

[DistributedEvent("orders/created")]
public sealed record ClusterOrderCreatedEvent(string OrderRef, string Sku, decimal Amount) : IEvent;
