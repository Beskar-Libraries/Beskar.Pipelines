using System.Text.Json;
using System.Text.Json.Serialization;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed class ThrowingSseItemConverter : JsonConverter<ThrowingSseItem>
{
   public override ThrowingSseItem Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
      => throw new NotSupportedException();

   public override void Write(Utf8JsonWriter writer, ThrowingSseItem value, JsonSerializerOptions options)
   {
      if (value.ThrowOnSerialize)
      {
         throw new InvalidOperationException("sse-serialize-boom");
      }

      writer.WriteStartObject();
      writer.WriteNumber("id", value.Id);
      writer.WriteEndObject();
   }
}
