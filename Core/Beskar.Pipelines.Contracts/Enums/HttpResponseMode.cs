using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Pipelines.Contracts.Enums;

/// <summary>
/// Controls how a declarative <c>[HttpEndpoint]</c> writes the HTTP response.
/// </summary>
[FastEnum]
public enum HttpResponseMode : byte
{
   /// <summary>Serializes the handler result as reflection-free JSON (or 204 No Content for <c>PipelineUnit</c>).</summary>
   Json = 0,

   /// <summary>Handler streams bytes directly to <c>IOutputPipeTransport.OutputPipe</c>; only errors short-circuited before headers start are written as JSON.</summary>
   Pipe = 1
}
