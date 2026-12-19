using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Pipelines.Contracts.Enums;

/// <summary>
/// Controls how a declarative <c>[HttpEndpoint]</c> reads the incoming HTTP request body.
/// </summary>
[FastEnum]
public enum HttpBodyMode : byte
{
   /// <summary>Deserializes JSON automatically for POST/PUT/PATCH requests with body fields; skips body reading for GET/DELETE/HEAD.</summary>
   Auto = 0,

   /// <summary>Never reads or deserializes the HTTP request body.</summary>
   None = 1,

   /// <summary>Deserializes the HTTP request body using source-generated JSON.</summary>
   Json = 2,

   /// <summary>Leaves the raw <c>PipeReader</c> untouched for zero-copy streaming inside the handler via <c>IInputPipeTransport</c>.</summary>
   Pipe = 3,

   /// <summary>Reads <c>application/x-www-form-urlencoded</c> or <c>multipart/form-data</c> fields and files, binding <c>[FromFormParam]</c> values and exposing <c>IFormTransport</c>.</summary>
   Form = 4
}
