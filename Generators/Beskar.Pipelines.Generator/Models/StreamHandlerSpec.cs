using Beskar.Pipelines.Generator.Helpers.Diagnostics;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct StreamHandlerSpec(
   HandlerLifetimeKind Lifetime,
   string HandlerTypeGlobalName,
   string QueryTypeGlobalName,
   string QueryDisplayName,
   string ItemTypeGlobalName,
   HttpEndpointSpec HttpEndpoint,
   LocationSpec? Location);
