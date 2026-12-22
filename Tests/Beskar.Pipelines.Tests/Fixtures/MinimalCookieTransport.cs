using System.Diagnostics.CodeAnalysis;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

internal sealed class MinimalCookieTransport : ICookieTransport
{
   public string? LastName { get; private set; }
   public string? LastValue { get; private set; }
   public CookieSpec LastSpec { get; private set; }

   public bool TryGetCookie(string name, [NotNullWhen(true)] out string? value)
   {
      value = null;
      return false;
   }

   public void SetCookie(string name, string value, in CookieSpec spec = default)
   {
      LastName = name;
      LastValue = value;
      LastSpec = spec;
   }

   public void DeleteCookie(string name, string path = "/", string? domain = null)
   {
      LastName = name;
      LastValue = null;
      LastSpec = new CookieSpec(Path: path, Domain: domain);
   }
}
