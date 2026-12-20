using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Beskar.Pipelines.Mqtt.Tests.Fixtures;

[JsonSerializable(typeof(MqttTestEvent))]
public sealed partial class RelaxedEncoderJsonContext : JsonSerializerContext
{
   public static RelaxedEncoderJsonContext CreateRelaxed()
      => new(new JsonSerializerOptions
      {
         PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
         Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
      });
}
