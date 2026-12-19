namespace Beskar.Pipelines.Caching;

internal readonly record struct ResponseCacheEntry(long ExpiresAtUnixSeconds, object? Value);
