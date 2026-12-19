using Beskar.Pipelines.Generator.Helpers.Diagnostics;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct StreamHandlerSpec(
   HandlerLifetimeKind Lifetime,
   bool IsPubliclyAccessible,
   string HandlerTypeGlobalName,
   string QueryTypeGlobalName,
   string QueryDisplayName,
   string ItemTypeGlobalName,
   AuthMetadataSpec Auth,
   HttpEndpointSpec HttpEndpoint,
   LocationSpec? Location);
