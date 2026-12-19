using Beskar.Pipelines.Contracts.Interfaces;

namespace Shared.Contracts;

public sealed record OrderPlacedEvent(string OrderId, string Sku, decimal Total) : IEvent;
