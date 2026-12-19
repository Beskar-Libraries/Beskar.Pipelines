using Beskar.Pipelines.Generator.Helpers.Diagnostics;
using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct StreamHandlerSpec(
   HandlerLifetimeKind Lifetime,
   bool IsPubliclyAccessible,
   string HandlerTypeGlobalName,
   string QueryTypeGlobalName,
   string QueryDisplayName,
   string ItemTypeGlobalName,
   SequenceArray<string> QueryAttributeMetadataNames,
   SequenceArray<string> QueryInterfaceMetadataNames,
   AuthMetadataSpec Auth,
   HttpEndpointSpec HttpEndpoint,
   LocationSpec? Location);
