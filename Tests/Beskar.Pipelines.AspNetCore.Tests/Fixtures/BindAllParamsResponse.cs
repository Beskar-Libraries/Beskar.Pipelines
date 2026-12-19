namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed record BindAllParamsResponse(Guid Id, int Count, TestPriority Priority, string? Tenant, string? Theme);
