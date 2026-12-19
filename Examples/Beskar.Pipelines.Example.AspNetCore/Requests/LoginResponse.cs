namespace Beskar.Pipelines.Example.AspNetCore.Requests;

public sealed record LoginResponse(string UserId, string DisplayName, string AccessToken, string Language);
