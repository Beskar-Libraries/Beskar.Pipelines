using System.Diagnostics.CodeAnalysis;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Auth;

/// <summary>
/// Fail-closed default <see cref="ITokenAuthenticator"/> rejecting all tokens until authentication is configured.
/// </summary>
public sealed class RejectAllTokenAuthenticator : ITokenAuthenticator
{
   /// <summary>Shared singleton instance.</summary>
   public static RejectAllTokenAuthenticator Shared { get; } = new();

   /// <inheritdoc />
   public string IssueToken(PipelinePrincipal principal)
      => throw new InvalidOperationException("No ITokenAuthenticator has been configured. Call UseHmacAuthentication(...) or UseAuthenticator<T>().");

   /// <inheritdoc />
   public bool TryAuthenticate(ReadOnlySpan<char> token, [NotNullWhen(true)] out PipelinePrincipal? principal)
   {
      principal = null;
      return false;
   }
}
