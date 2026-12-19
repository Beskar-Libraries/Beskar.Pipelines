namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed record MixedPostOrderResponse(
   string Tenant,
   TestPriority Priority,
   string? Client,
   string? Preference,
   string Sku,
   decimal Amount);
