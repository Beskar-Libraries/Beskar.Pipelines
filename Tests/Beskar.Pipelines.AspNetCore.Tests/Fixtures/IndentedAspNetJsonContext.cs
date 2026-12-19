using System.Text.Json.Serialization;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(MixedPostOrderResponse))]
public sealed partial class IndentedAspNetJsonContext : JsonSerializerContext;
