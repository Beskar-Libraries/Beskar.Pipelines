using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

internal sealed class ThrowingAuthorizationFailureObserver : IPipelineAuthorizationFailureObserver
{
   public int Calls { get; private set; }

   public ValueTask OnAuthorizationFailedAsync<TRequest>(
      string requestName,
      PipelineError error,
      PipelineContext context,
      CancellationToken ct)
   {
      Calls++;
      throw new InvalidOperationException("observer-boom");
   }
}
