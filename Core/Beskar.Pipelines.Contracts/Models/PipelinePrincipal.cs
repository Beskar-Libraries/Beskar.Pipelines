using System.Globalization;

namespace Beskar.Pipelines.Contracts.Models;

/// <summary>
/// Lightweight, immutable authenticated principal replacing reflection-heavy claim abstractions.
/// </summary>
public sealed class PipelinePrincipal
{
   /// <summary>Shared anonymous principal singleton.</summary>
   public static PipelinePrincipal Anonymous { get; } = new(
      isAuthenticated: false,
      userId: string.Empty,
      displayName: string.Empty,
      tenantId: null,
      roles: [],
      scopes: [],
      expiresAtUtc: DateTimeOffset.MinValue,
      tokenId: string.Empty);

   /// <summary>Initializes an authenticated principal.</summary>
   public PipelinePrincipal(
      string userId,
      string displayName,
      string? tenantId,
      string[] roles,
      string[] scopes,
      DateTimeOffset expiresAtUtc,
      string? tokenId = null)
      : this(
         true,
         userId ?? throw new ArgumentNullException(nameof(userId)),
         displayName ?? string.Empty,
         tenantId,
         roles ?? [],
         scopes ?? [],
         expiresAtUtc,
         string.IsNullOrWhiteSpace(tokenId) ? Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) : tokenId)
   {
   }

   private PipelinePrincipal(
      bool isAuthenticated,
      string userId,
      string displayName,
      string? tenantId,
      string[] roles,
      string[] scopes,
      DateTimeOffset expiresAtUtc,
      string tokenId)
   {
      string[] rolesCopy = roles is { Length: > 0 } ? [.. roles] : [];
      string[] scopesCopy = scopes is { Length: > 0 } ? [.. scopes] : [];

      IsAuthenticated = isAuthenticated;
      UserId = userId;
      DisplayName = displayName;
      TenantId = tenantId;
      Roles = rolesCopy;
      Scopes = scopesCopy;
      ExpiresAtUtc = expiresAtUtc;
      TokenId = tokenId;
      PartitionKey = BuildPartitionKey(isAuthenticated, tenantId, userId);
   }

   private static string BuildPartitionKey(bool isAuthenticated, string? tenantId, string userId)
   {
      if (!isAuthenticated)
      {
         return string.Empty;
      }

      if (string.IsNullOrEmpty(tenantId))
      {
         return string.Create(CultureInfo.InvariantCulture, $"u:{userId.Length}:{userId}");
      }

      return string.Create(CultureInfo.InvariantCulture, $"t:{tenantId.Length}:{tenantId}|u:{userId.Length}:{userId}");
   }

   /// <summary>Whether the caller was authenticated.</summary>
   public bool IsAuthenticated { get; }

   /// <summary>Unique caller identifier.</summary>
   public string UserId { get; }

   /// <summary>Human-readable display name.</summary>
   public string DisplayName { get; }

   /// <summary>Optional tenant identifier.</summary>
   public string? TenantId { get; }

   /// <summary>Assigned roles.</summary>
   public ReadOnlyMemory<string> Roles { get; }

   /// <summary>Granted permission scopes.</summary>
   public ReadOnlyMemory<string> Scopes { get; }

   /// <summary>UTC expiration timestamp of the backing session or token.</summary>
   public DateTimeOffset ExpiresAtUtc { get; }

   /// <summary>Unique token identifier (<c>jti</c>) used for immediate server-side revocation.</summary>
   public string TokenId { get; }

   /// <summary>Pre-formatted, length-prefixed multi-tenant partition key (<c>t:len:tenantId|u:len:userId</c> or <c>u:len:userId</c>) used by rate limiting, idempotency, and response caching with zero per-request allocation.</summary>
   public string PartitionKey { get; }

   /// <summary>Returns <see langword="true"/> when the principal holds <paramref name="role"/>.</summary>
   public bool HasRole(string role)
   {
      var span = Roles.Span;

      for (var i = 0; i < span.Length; i++)
      {
         if (string.Equals(span[i], role, StringComparison.OrdinalIgnoreCase))
         {
            return true;
         }
      }

      return false;
   }

   /// <summary>Returns <see langword="true"/> when the principal holds at least one of <paramref name="requiredRoles"/>.</summary>
   public bool HasAnyRole(ReadOnlySpan<string> requiredRoles)
   {
      if (requiredRoles.IsEmpty)
      {
         return true;
      }

      for (var i = 0; i < requiredRoles.Length; i++)
      {
         if (HasRole(requiredRoles[i]))
         {
            return true;
         }
      }

      return false;
   }

   /// <summary>Returns <see langword="true"/> when the principal holds all <paramref name="requiredScopes"/>.</summary>
   public bool HasAllScopes(ReadOnlySpan<string> requiredScopes)
   {
      if (requiredScopes.IsEmpty)
      {
         return true;
      }

      var held = Scopes.Span;

      for (var i = 0; i < requiredScopes.Length; i++)
      {
         var found = false;

         for (var j = 0; j < held.Length; j++)
         {
            if (string.Equals(held[j], requiredScopes[i], StringComparison.Ordinal))
            {
               found = true;
               break;
            }
         }

         if (!found)
         {
            return false;
         }
      }

      return true;
   }
}
