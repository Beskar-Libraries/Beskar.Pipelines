namespace Beskar.Pipelines.Example.AspNetCore.Requests;

public sealed record OrderCreatedResponse(string OrderId, string Sku, int Quantity, string CreatedBy);
