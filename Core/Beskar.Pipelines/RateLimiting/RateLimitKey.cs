namespace Beskar.Pipelines.RateLimiting;

internal readonly record struct RateLimitKey(string Bucket, string PartitionKey);
