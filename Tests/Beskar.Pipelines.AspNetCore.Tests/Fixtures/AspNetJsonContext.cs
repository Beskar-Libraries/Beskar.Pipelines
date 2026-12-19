using System.Text.Json.Serialization;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BindAllParamsResponse))]
[JsonSerializable(typeof(MixedPostOrderCommand))]
[JsonSerializable(typeof(MixedPostOrderResponse))]
[JsonSerializable(typeof(SubmitProfileFormResponse))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
public sealed partial class AspNetJsonContext : JsonSerializerContext;
