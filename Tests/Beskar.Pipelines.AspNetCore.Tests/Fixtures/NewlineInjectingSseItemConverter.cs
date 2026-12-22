using System.Text.Json;
using System.Text.Json.Serialization;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed class NewlineInjectingSseItemConverter : JsonConverter<NewlineInjectingSseItem>
{
   public override NewlineInjectingSseItem Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
      => throw new NotSupportedException();

   public override void Write(Utf8JsonWriter writer, NewlineInjectingSseItem value, JsonSerializerOptions options)
      => writer.WriteRawValue(value.Payload, skipInputValidation: true);
}
