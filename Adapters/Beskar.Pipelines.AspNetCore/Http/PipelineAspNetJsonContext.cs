using System.Text.Json.Serialization;

namespace Beskar.Pipelines.AspNetCore.Http;

/// <summary>
/// Source-generated JSON serialization context for <see cref="PipelineErrorResponse"/>.
/// </summary>
[JsonSourceGenerationOptions(
   PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
   DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PipelineErrorResponse))]
public sealed partial class PipelineAspNetJsonContext : JsonSerializerContext;
