using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Models;

internal readonly record struct HttpEndpointSpec(
   bool IsPresent,
   string Method,
   string Route,
   int SuccessStatusCode,
   byte BodyMode,
   byte ResponseMode,
   string SseEventName,
   bool ResponseIsPipelineResult,
   bool ResponseIsPipelineUnit,
   string ResponseInnerTypeGlobalName,
   bool CanUseWithExpression,
   SequenceArray<HttpParamSpec> Parameters);
