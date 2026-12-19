using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct HandlerSpec(
   RequestKind Kind,
   HandlerLifetimeKind Lifetime,
   bool IsPubliclyAccessible,
   string HandlerTypeGlobalName,
   string RequestTypeGlobalName,
   string RequestDisplayName,
   string ResponseTypeGlobalName,
   string ResponseDisplayName,
   bool ResponseImplementsFailureFactory,
   bool ResponseImplementsResultInspectable,
   TypeTraitsSpec RequestTraits,
   TypeTraitsSpec ResponseTraits,
   string PipelineName,
   bool IsRawPipeline,
   bool AllowAnonymous,
   SequenceArray<string> SkippedStageOpenGlobalNames,
   SequenceArray<string> RequestAttributeMetadataNames,
   SequenceArray<string> RequestInterfaceMetadataNames,
   AuthMetadataSpec Auth,
   RateLimitMetadataSpec RateLimit,
   IdempotencyMetadataSpec Idempotency,
   ConcurrencyLimitMetadataSpec ConcurrencyLimit,
   ResponseCacheMetadataSpec ResponseCache,
   RetryMetadataSpec Retry,
   int? TimeoutMilliseconds,
   HttpEndpointSpec HttpEndpoint,
   bool HasInvalidHttpBinding);
