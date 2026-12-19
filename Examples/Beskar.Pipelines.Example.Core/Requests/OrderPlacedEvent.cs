using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Example.Core.Requests;

public sealed record OrderPlacedEvent(string OrderId, string Sku, int Quantity) : IEvent;
