namespace Billing.Module.Requests;

public sealed record InvoiceReceipt(string InvoiceId, string OrderId, decimal ChargedAmount, string ChargedBy);
