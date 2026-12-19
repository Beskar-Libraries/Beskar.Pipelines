using System.Collections.Concurrent;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class RecordingExceptionObserver : IPipelineExceptionObserver
{
   public ConcurrentQueue<(string RequestName, Exception Exception)> Captured { get; } = new();

   public void OnException(Exception exception, string requestName, PipelineContext context)
      => Captured.Enqueue((requestName, exception));
}
