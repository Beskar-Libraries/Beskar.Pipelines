using System.Text.Json.Serialization;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BindAllParamsResponse))]
[JsonSerializable(typeof(int))]
public sealed partial class AspNetJsonContext : JsonSerializerContext;
