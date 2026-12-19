using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Transports;

/// <summary>
/// Outgoing cookie mutation recorded by <see cref="InMemoryTransportContext"/>.
/// </summary>
public readonly record struct RecordedCookie(string Name, string Value, CookieSpec Spec);
