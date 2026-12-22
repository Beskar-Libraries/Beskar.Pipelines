using System.Diagnostics.CodeAnalysis;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

internal sealed class StaticPrincipalTokenAuthenticator(PipelinePrincipal principal) : ITokenAuthenticator
{
   public bool TryAuthenticate(ReadOnlySpan<char> token, [NotNullWhen(true)] out PipelinePrincipal? result)
   {
      if (token.SequenceEqual("custom-valid".AsSpan()))
      {
         result = principal;
         return true;
      }

      result = null;
      return false;
   }

   public string IssueToken(PipelinePrincipal target)
      => "custom-valid";
}
