using System.Globalization;
using Beskar.Pipelines;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Example.MultiAssembly.Host.Requests;
using Beskar.Pipelines.Transports;
using Billing.Module.Requests;
using Microsoft.Extensions.DependencyInjection;
using Orders.Module.Requests;
using Shared.Contracts;

Console.WriteLine("=== Beskar.Pipelines Multi-Assembly Modular Monolith Example ===");
Console.WriteLine();

var eventLog = new ModuleEventLog();
var services = new ServiceCollection();

services.AddSingleton(eventLog);

services
   .AddBeskarPipelines()
   .UseHmacAuthentication(auth => auth.SecretKey = "multi-assembly-example-secret-32b!")
   .AddOrdersModulePipelineHandlers()
   .AddBillingModulePipelineHandlers()
   .AddGeneratedPipelineHandlers();

await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
{
   ValidateOnBuild = true,
   ValidateScopes = true
});

var authenticator = provider.GetRequiredService<ITokenAuthenticator>();
var token = authenticator.IssueToken(new PipelinePrincipal(
   userId: "user-42",
   displayName: "Din Djarin",
   tenantId: "guild-eu",
   roles: ["member", "admin"],
   scopes: [],
   expiresAtUtc: DateTimeOffset.UtcNow.AddHours(1)));

await using var scope = provider.CreateAsyncScope();
var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

Console.WriteLine("[1] Dispatching Host assembly [RawPipeline] query:");
var status = await dispatcher.SendAsync(new HostStatusQuery(), new InMemoryTransportContext());
Console.WriteLine($"    HostStatusQuery -> {status}");

Console.WriteLine();
Console.WriteLine("[2] Dispatching Orders.Module command (handler is internal to Orders.Module):");
var orderTransport = new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}");
var orderResult = await dispatcher.SendAsync(new PlaceOrderCommand("BESKAR-PLATE", 2, 249.50m), orderTransport);
Console.WriteLine(string.Create(
   CultureInfo.InvariantCulture,
   $"    PlaceOrderCommand -> {orderResult.Value!.OrderId} ({orderResult.Value.Quantity}x {orderResult.Value.Sku} = {orderResult.Value.Total:F2})"));

Console.WriteLine();
Console.WriteLine("[3] Cross-assembly OrderPlacedEvent fan-out (published by Orders.Module -> handled in Orders.Module + Billing.Module):");

foreach (var entry in eventLog.Entries)
{
   Console.WriteLine($"    {entry}");
}

Console.WriteLine();
Console.WriteLine("[4] Dispatching Billing.Module command (handler is internal to Billing.Module):");
var invoiceTransport = new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}");
var invoiceResult = await dispatcher.SendAsync(
   new ChargeInvoiceCommand(orderResult.Value.OrderId, orderResult.Value.Total),
   invoiceTransport);

Console.WriteLine(string.Create(
   CultureInfo.InvariantCulture,
   $"    ChargeInvoiceCommand -> {invoiceResult.Value!.InvoiceId} for {invoiceResult.Value.OrderId} ({invoiceResult.Value.ChargedAmount:F2} by {invoiceResult.Value.ChargedBy})"));
