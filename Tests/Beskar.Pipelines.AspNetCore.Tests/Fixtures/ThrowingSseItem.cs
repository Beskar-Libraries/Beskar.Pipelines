using System.Text.Json;
using System.Text.Json.Serialization;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed record ThrowingSseItem(int Id, bool ThrowOnSerialize);
