using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Pipelines.Contracts.Enums;

/// <summary>
/// Framework-agnostic SameSite cookie policy.
/// </summary>
[FastEnum]
public enum CookieSameSite : byte
{
   /// <summary>No SameSite attribute emitted.</summary>
   Unspecified = 0,

   /// <summary>Cookie sent on cross-site requests (requires Secure).</summary>
   None = 1,

   /// <summary>Cookie sent on top-level navigations and same-site requests.</summary>
   Lax = 2,

   /// <summary>Cookie sent strictly on same-site requests.</summary>
   Strict = 3
}
