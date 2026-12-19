namespace Orders.Module.Requests;

public sealed record OrderReceipt(string OrderId, string Sku, int Quantity, decimal Total, string PlacedBy);
