using Beskar.Pipelines.Contracts.Enums;

namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Declaratively maps a command, query, or stream query to an HTTP endpoint generated at compile time with zero reflection.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class HttpEndpointAttribute(string method, string route) : Attribute
{
   /// <summary>HTTP verb (<c>"GET"</c>, <c>"POST"</c>, <c>"PUT"</c>, <c>"PATCH"</c>, <c>"DELETE"</c>).</summary>
   public string Method { get; } = method;

   /// <summary>Route template (for example, <c>"/orders/{id}"</c>).</summary>
   public string Route { get; } = route;

   /// <summary>HTTP status code emitted on success (defaults to 200, or 204 for <c>PipelineUnit</c> when left at 0).</summary>
   public int SuccessStatusCode { get; init; }

   /// <summary>Controls whether and how the incoming HTTP body is read.</summary>
   public HttpBodyMode BodyMode { get; init; } = HttpBodyMode.Auto;

   /// <summary>Controls whether the response is serialized as JSON or streamed directly via <c>IOutputPipeTransport</c>.</summary>
   public HttpResponseMode ResponseMode { get; init; } = HttpResponseMode.Json;

   /// <summary>Server-Sent Events <c>event:</c> name used when mapping an <c>IStreamQuery&lt;T&gt;</c>.</summary>
   public string SseEventName { get; init; } = "message";
}
