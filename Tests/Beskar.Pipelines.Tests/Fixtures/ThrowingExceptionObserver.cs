using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class ThrowingExceptionObserver : IPipelineExceptionObserver
{
   public int Calls { get; private set; }

   public void OnException(Exception exception, string requestName, PipelineContext context)
   {
      Calls++;
      throw new InvalidOperationException("Observer fault.");
   }
}
