namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Immutable compile-time authorization requirement passed from generated dispatchers to authorization stages.
/// </summary>
public sealed class AuthorizationRequirement(string[] roles, string[] scopes)
{
   /// <summary>Shared requirement permitting any authenticated caller.</summary>
   public static AuthorizationRequirement AuthenticatedOnly { get; } = new([], []);

   /// <summary>Allowed roles (caller must match at least one when non-empty).</summary>
   public ReadOnlyMemory<string> Roles { get; } = roles is { Length: > 0 } ? (string[])[.. roles] : ReadOnlyMemory<string>.Empty;

   /// <summary>Required scopes (caller must hold all when non-empty).</summary>
   public ReadOnlyMemory<string> Scopes { get; } = scopes is { Length: > 0 } ? (string[])[.. scopes] : ReadOnlyMemory<string>.Empty;
}
