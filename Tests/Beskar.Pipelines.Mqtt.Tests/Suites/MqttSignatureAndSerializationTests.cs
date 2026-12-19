using System.Text;
using Beskar.Pipelines.Mqtt.Internal;
using Beskar.Pipelines.Mqtt.Revocation;
using Beskar.Pipelines.Mqtt.Security;
using Beskar.Pipelines.Mqtt.Serialization;
using Beskar.Pipelines.Mqtt.Tests.Fixtures;

namespace Beskar.Pipelines.Mqtt.Tests.Suites;

public sealed class MqttSignatureAndSerializationTests
{
   [Test]
   public async Task TopicBoundHmacVerifiesSmallAndOversizedInputsAndRejectsCrossTopicReplay()
   {
      var key = Encoding.UTF8.GetBytes("test-hmac-secret-key-32-bytes!!!");
      var topic = "beskar/pipelines/events/orders/created";
      var topicUtf8 = Encoding.UTF8.GetBytes(topic);
      var smallPayload = Encoding.UTF8.GetBytes("""{"orderId":"A1","amount":10}""");

      var sig = new byte[MqttPipelineSignature.SignatureUtf8Length];
      MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, smallPayload, key, sig);

      var validSmall = MqttPipelineSignature.VerifySignature(topic.AsSpan(), smallPayload, sig, key);
      var crossTopic = MqttPipelineSignature.VerifySignature("beskar/pipelines/events/orders/other".AsSpan(), smallPayload, sig, key);
      var wrongLength = MqttPipelineSignature.VerifySignature(topic.AsSpan(), smallPayload, "sha256=short"u8, key);

      var longTopic = "beskar/pipelines/events/" + new string('a', 300);
      var longTopicUtf8 = Encoding.UTF8.GetBytes(longTopic);
      var largePayload = Encoding.UTF8.GetBytes(new string('z', 1024));

      MqttPipelineSignature.WriteSignatureUtf8(longTopicUtf8, largePayload, key, sig);

      var validLarge = MqttPipelineSignature.VerifySignature(longTopic.AsSpan(), largePayload, sig, key);

      await Assert.That(validSmall).IsTrue();
      await Assert.That(crossTopic).IsFalse();
      await Assert.That(wrongLength).IsFalse();
      await Assert.That(validLarge).IsTrue();
   }

   [Test]
   public async Task PrefixValidationAndRevocationSegmentEncodingPreventTopicInjection()
   {
      await Assert.That(MqttPipelineSignature.NormalizePrefix("/beskar/pipelines/", "p")).IsEqualTo("beskar/pipelines");
      await Assert.That(() => MqttPipelineSignature.NormalizePrefix("beskar/+/bad", "p")).Throws<ArgumentException>();
      await Assert.That(() => MqttPipelineSignature.NormalizePrefix("beskar/#", "p")).Throws<ArgumentException>();

      var plain = MqttTokenRevocationSync.EncodeTopicSegment("tok_123.abc-9");
      var special = MqttTokenRevocationSync.EncodeTopicSegment("bad/token+#inject");

      await Assert.That(plain).IsEqualTo("tok_123.abc-9");
      await Assert.That(special.StartsWith("~", StringComparison.Ordinal)).IsTrue();
      await Assert.That(special.Contains('/')).IsFalse();
      await Assert.That(special.Contains('+')).IsFalse();
      await Assert.That(special.Contains('#')).IsFalse();
   }

   [Test]
   public async Task JsonContextSerializerRoundTripsAndRejectsUnregisteredTypes()
   {
      var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);

      using var writer = new PooledByteBufferWriter(64);
      serializer.Serialize(new MqttTestEvent("ORD-7", 99.50m), writer);

      var roundTrip = serializer.Deserialize<MqttTestEvent>(writer.WrittenSpan);
      var empty = serializer.Deserialize<MqttTestEvent>([]);

      await Assert.That(roundTrip).IsNotNull();
      await Assert.That(roundTrip!.OrderId).IsEqualTo("ORD-7");
      await Assert.That(roundTrip.Amount).IsEqualTo(99.50m);
      await Assert.That(empty).IsNull();

      await Assert.That(() =>
      {
         using var w = new PooledByteBufferWriter(64);
         serializer.Serialize(new MqttUnregisteredEvent("x"), w);
      }).Throws<InvalidOperationException>();
   }

   [Test]
   public async Task PooledByteBufferWriterGrowsAndDisposesIdempotently()
   {
      var writer = new PooledByteBufferWriter(64);
      var chunk = new byte[512];
      Array.Fill(chunk, (byte)0x5A);

      var span = writer.GetSpan(512);
      chunk.CopyTo(span);
      writer.Advance(512);

      await Assert.That(writer.WrittenSpan.Length).IsEqualTo(512);
      await Assert.That(writer.WrittenSpan[511]).IsEqualTo((byte)0x5A);

      writer.Dispose();
      writer.Dispose();
   }
}
