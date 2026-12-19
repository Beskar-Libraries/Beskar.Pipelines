using System.Collections.Concurrent;

namespace Shared.Contracts;

public sealed class ModuleEventLog
{
   public ConcurrentQueue<string> Entries { get; } = new();
}
