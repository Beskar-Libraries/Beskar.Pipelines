namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Marks a command, query, or stream query as requiring authentication, with optional role or scope constraints.
/// Discovered at compile time so anonymous requests incur zero authorization overhead.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AuthorizeAttribute : Attribute
{
   /// <summary>Allowed roles; the authenticated caller must match at least one when non-empty.</summary>
   public string[] Roles { get; init; } = [];

   /// <summary>Required permission scopes; the authenticated caller must hold all when non-empty.</summary>
   public string[] Scopes { get; init; } = [];
}
