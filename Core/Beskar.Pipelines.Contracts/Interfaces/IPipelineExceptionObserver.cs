using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Contracts.Interfaces;

/// <summary>
/// Optional observer notified whenever the exception-shielding stage intercepts an unhandled handler exception.
/// </summary>
public interface IPipelineExceptionObserver
{
   /// <summary>Called when <paramref name="exception"/> escapes a handler or inner stage.</summary>
   public void OnException(Exception exception, string requestName, PipelineContext context);
}
