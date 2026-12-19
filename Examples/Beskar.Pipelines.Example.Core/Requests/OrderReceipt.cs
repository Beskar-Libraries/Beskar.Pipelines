namespace Beskar.Pipelines.Example.Core.Requests;

public sealed record OrderReceipt(string OrderId, string Sku, int Quantity, string PlacedBy, string Language);
