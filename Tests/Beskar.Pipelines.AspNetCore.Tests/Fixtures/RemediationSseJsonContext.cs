using System.Text.Json.Serialization;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

[JsonSerializable(typeof(ThrowingSseItem))]
[JsonSerializable(typeof(NewlineInjectingSseItem))]
internal sealed partial class RemediationSseJsonContext : JsonSerializerContext;
