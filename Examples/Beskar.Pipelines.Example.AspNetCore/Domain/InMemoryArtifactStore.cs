using System.Collections.Concurrent;

namespace Beskar.Pipelines.Example.AspNetCore.Domain;

public sealed class InMemoryArtifactStore
{
   private readonly ConcurrentDictionary<string, byte[]> _artifacts = new(StringComparer.OrdinalIgnoreCase);

   public void Save(string name, byte[] bytes)
      => _artifacts[name] = bytes;

   public bool TryGet(string name, out byte[] bytes)
      => _artifacts.TryGetValue(name, out bytes!);
}
