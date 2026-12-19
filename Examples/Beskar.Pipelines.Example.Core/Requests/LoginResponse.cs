namespace Beskar.Pipelines.Example.Core.Requests;

public sealed record LoginResponse(string UserId, string DisplayName, string AccessToken, string Language);
