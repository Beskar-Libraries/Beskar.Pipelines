namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct EventHandlerRegistrationSpec(
   string HandlerTypeGlobalName,
   HandlerLifetimeKind Lifetime);
