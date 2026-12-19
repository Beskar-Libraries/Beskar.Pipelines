using System.Diagnostics.CodeAnalysis;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Pluggable token issuer and verifier used by built-in authorization stages and handlers.
/// </summary>
public interface ITokenAuthenticator
{
   /// <summary>Issues a signed credential token representing <paramref name="principal"/>.</summary>
   public string IssueToken(PipelinePrincipal principal);

   /// <summary>Validates <paramref name="token"/> and produces the verified <see cref="PipelinePrincipal"/>.</summary>
   public bool TryAuthenticate(ReadOnlySpan<char> token, [NotNullWhen(true)] out PipelinePrincipal? principal);
}
