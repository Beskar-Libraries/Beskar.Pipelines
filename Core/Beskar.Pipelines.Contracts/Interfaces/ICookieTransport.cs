using System.Diagnostics.CodeAnalysis;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Optional transport capability for reading, setting, and deleting cookies independently of any web framework.
/// </summary>
public interface ICookieTransport
{
   /// <summary>Reads an incoming cookie value by <paramref name="name"/>.</summary>
   public bool TryGetCookie(string name, [NotNullWhen(true)] out string? value);

   /// <summary>Emits a response cookie according to <paramref name="spec"/>.</summary>
   public void SetCookie(string name, string value, in CookieSpec spec = default);

   /// <summary>Instructs the client to delete the cookie identified by <paramref name="name"/>.</summary>
   public void DeleteCookie(string name, string path = "/", string? domain = null);

   /// <summary>Instructs the client to delete the cookie identified by <paramref name="name"/> while preserving security attributes from <paramref name="spec"/>.</summary>
   public void DeleteCookie(string name, in CookieSpec spec)
      => DeleteCookie(name, string.IsNullOrEmpty(spec.Path) ? "/" : spec.Path, spec.Domain);
}
