using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed class RecordingExceptionObserver : IPipelineExceptionObserver
{
   public List<(Exception Exception, string RequestName, PipelineContext Context)> Recorded { get; } = [];

   public void OnException(Exception exception, string requestName, PipelineContext context)
      => Recorded.Add((exception, requestName, context));
}
