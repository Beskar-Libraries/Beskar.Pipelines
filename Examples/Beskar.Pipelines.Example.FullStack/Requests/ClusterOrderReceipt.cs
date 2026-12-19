namespace Beskar.Pipelines.Example.FullStack.Requests;

public sealed record ClusterOrderReceipt(string OrderRef, string Sku, decimal Amount, string ActorId);
