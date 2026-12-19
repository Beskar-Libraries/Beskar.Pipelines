using System.Collections.Concurrent;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class StageTraceLog
{
   public ConcurrentQueue<string> Events { get; } = new();
}
