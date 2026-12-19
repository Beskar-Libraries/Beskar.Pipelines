namespace Beskar.Pipelines.Example.AspNetCore.Requests;

public sealed record ProfileResponse(string UserId, string DisplayName, string Language, string? ClientApp, string[] Roles);
