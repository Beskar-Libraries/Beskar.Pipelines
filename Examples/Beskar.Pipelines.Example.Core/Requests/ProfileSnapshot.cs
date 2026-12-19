namespace Beskar.Pipelines.Example.Core.Requests;

public sealed record ProfileSnapshot(string UserId, string DisplayName, string? TenantId, string Language, int FetchCount);
