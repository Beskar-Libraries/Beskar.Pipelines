namespace Beskar.Pipelines.Caching;

internal readonly record struct ResponseCacheEntry(long ExpiresAtUtcTicks, object? Value);
