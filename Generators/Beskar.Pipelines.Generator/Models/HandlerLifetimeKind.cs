namespace Beskar.Pipelines.Generator.Models;

internal enum HandlerLifetimeKind : byte
{
   Scoped = 0,
   Singleton = 1,
   Transient = 2
}
