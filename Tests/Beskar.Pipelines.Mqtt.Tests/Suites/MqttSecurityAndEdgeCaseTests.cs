using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Memory.Extensions;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Mqtt.Bridge;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Revocation;
using Beskar.Pipelines.Mqtt.Security;
using Beskar.Pipelines.Mqtt.Serialization;
using Beskar.Pipelines.Mqtt.Server;
using Beskar.Pipelines.Mqtt.Tests.Fixtures;
using Beskar.Pipelines.Transports;

namespace Beskar.Pipelines.Mqtt.Tests.Suites;

public sealed class MqttSecurityAndEdgeCaseTests
{
   [Test]
   public async Task GovernanceBlocksDuplicateSignatureTamperedPayloadAllowsCaseInsensitiveHeaderAndDetachesOnDispose()
   {
      const string secret = "gov-security-secret-key-32-bytes";
      var keyBytes = Encoding.UTF8.GetBytes(secret);
      var endPoint = new MemoryEndPoint($"beskar-pipe-gov-sec-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var clock = new MqttTestClock();
      var governance = new MqttPipelineServerGovernance(broker, secret, timeProvider: clock);
      var client = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      await client.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("gov-sec-c").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         const string topic = "beskar/pipelines/events/orders/created";
         var topicUtf8 = Encoding.UTF8.GetBytes(topic);
         var payload = Encoding.UTF8.GetBytes("""{"orderId":"A1","amount":10}""");
         var tsUtf8 = Encoding.UTF8.GetBytes(clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));

         var baseline = new PublishOptions(128)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(payload),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         };
         baseline.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsUtf8);
         baseline.UserProperties.Add(MqttPipelineHeaders.RetainUtf8, MqttPipelineHeaders.RetainFalseUtf8);

         var validSig = new byte[MqttPipelineSignature.SignatureUtf8Length];
         MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, payload, baseline.UserProperties, "x-beskar-signature"u8, keyBytes, validSig);

         var dupPub = new PublishOptions(128)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(payload),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         };
         dupPub.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsUtf8);
         dupPub.UserProperties.Add(MqttPipelineHeaders.RetainUtf8, MqttPipelineHeaders.RetainFalseUtf8);
         dupPub.UserProperties.Add("x-beskar-signature"u8, validSig);
         dupPub.UserProperties.Add("X-BESKAR-SIGNATURE"u8, validSig);

         var dupRes = await client.PublishAsync(dupPub);
         await Assert.That(dupRes.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);

         var tamperedPub = new PublishOptions(128)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes("""{"orderId":"A1","amount":9999}""")),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         };
         tamperedPub.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsUtf8);
         tamperedPub.UserProperties.Add(MqttPipelineHeaders.RetainUtf8, MqttPipelineHeaders.RetainFalseUtf8);
         tamperedPub.UserProperties.Add("x-beskar-signature"u8, validSig);

         var tamperedRes = await client.PublishAsync(tamperedPub);
         await Assert.That(tamperedRes.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);

         var upperHeaderPub = new PublishOptions(128)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(payload),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         };
         upperHeaderPub.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsUtf8);
         upperHeaderPub.UserProperties.Add(MqttPipelineHeaders.RetainUtf8, MqttPipelineHeaders.RetainFalseUtf8);
         upperHeaderPub.UserProperties.Add("X-BESKAR-SIGNATURE"u8, validSig);

         var upperRes = await client.PublishAsync(upperHeaderPub);
         await Assert.That(upperRes.Success.ReasonCode).IsEqualTo(PubAckReasonCode.Success);
         await Assert.That(governance.TotalAllowed).IsEqualTo(1);
         await Assert.That(governance.TotalBlocked).IsEqualTo(2);

         governance.Dispose();
         governance.Dispose();

         var afterDisposeRes = await client.PublishAsync(new PublishOptions(64)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(payload),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         });

         await Assert.That(afterDisposeRes.Success.ReasonCode).IsEqualTo(PubAckReasonCode.Success);
      }
      finally
      {
         governance.Dispose();
         await client.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task SubscriberRejectsDuplicateSigWrongSecretMalformedAndNullJsonAndSupportsSelfEcho()
   {
      const string secret = "sub-sec-hmac-secret-32-bytes!!!!";
      var keyBytes = Encoding.UTF8.GetBytes(secret);
      var wrongKeyBytes = Encoding.UTF8.GetBytes("wrong-hmac-secret-32-bytes!!!!!!");
      var endPoint = new MemoryEndPoint($"beskar-pipe-sub-sec-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var pub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var subClient = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await pub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("sub-sec-pub").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await subClient.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("sub-sec-sub").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var reasons = new ConcurrentQueue<string>();
         var fourRejected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
         var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);

         await using var subscriber = new MqttEventSubscriber(subClient, serializer, new MqttPipelineOptions
         {
            NodeId = "node-echo",
            HmacSecret = secret,
            IgnoreOwnNodeEvents = false,
            OnRejectedMessage = (_, reason) =>
            {
               reasons.Enqueue(reason);

               if (reasons.Count >= 4)
               {
                  fourRejected.TrySetResult();
               }
            }
         });

         var selfDelivered = new TaskCompletionSource<MqttTestEvent>(TaskCreationOptions.RunContinuationsAsynchronously);

         await using var handle = await subscriber.SubscribeAsync<MqttTestEvent>("orders/#", (_, evt, _) =>
         {
            selfDelivered.TrySetResult(evt);
            return ValueTask.CompletedTask;
         });

         const string topic = "beskar/pipelines/events/orders/created";
         var topicUtf8 = Encoding.UTF8.GetBytes(topic);
         var validPayload = Encoding.UTF8.GetBytes("""{"orderId":"OK","amount":1}""");

         var goodSig = new byte[MqttPipelineSignature.SignatureUtf8Length];
         MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, validPayload, keyBytes, goodSig);

         var wrongSig = new byte[MqttPipelineSignature.SignatureUtf8Length];
         MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, validPayload, wrongKeyBytes, wrongSig);

         var malformedPayload = Encoding.UTF8.GetBytes("{broken-json");
         var nullPayload = Encoding.UTF8.GetBytes("null");
         var nowTs = Encoding.UTF8.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));

         var p1 = new PublishOptions(128) { TopicUtf8Bytes = topicUtf8, Payload = new ReadOnlySequence<byte>(validPayload), QualityOfService = QualityOfServiceType.AtLeastOnce };
         p1.UserProperties.Add("x-beskar-signature"u8, goodSig);
         p1.UserProperties.Add("x-beskar-signature"u8, goodSig);
         await pub.PublishAsync(p1);

         var p2 = new PublishOptions(128) { TopicUtf8Bytes = topicUtf8, Payload = new ReadOnlySequence<byte>(validPayload), QualityOfService = QualityOfServiceType.AtLeastOnce };
         p2.UserProperties.Add("x-beskar-signature"u8, wrongSig);
         await pub.PublishAsync(p2);

         var p3 = new PublishOptions(128) { TopicUtf8Bytes = topicUtf8, Payload = new ReadOnlySequence<byte>(malformedPayload), QualityOfService = QualityOfServiceType.AtLeastOnce };
         p3.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, nowTs);
         p3.UserProperties.Add(MqttPipelineHeaders.NonceUtf8, "nonce-malformed-1"u8);
         var malformedSig = new byte[MqttPipelineSignature.SignatureUtf8Length];
         MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, malformedPayload, p3.UserProperties, "x-beskar-signature"u8, keyBytes, malformedSig);
         p3.UserProperties.Add("x-beskar-signature"u8, malformedSig);
         await pub.PublishAsync(p3);

         var p4 = new PublishOptions(128) { TopicUtf8Bytes = topicUtf8, Payload = new ReadOnlySequence<byte>(nullPayload), QualityOfService = QualityOfServiceType.AtLeastOnce };
         p4.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, nowTs);
         p4.UserProperties.Add(MqttPipelineHeaders.NonceUtf8, "nonce-null-1"u8);
         var nullSig = new byte[MqttPipelineSignature.SignatureUtf8Length];
         MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, nullPayload, p4.UserProperties, "x-beskar-signature"u8, keyBytes, nullSig);
         p4.UserProperties.Add("x-beskar-signature"u8, nullSig);
         await pub.PublishAsync(p4);

         await fourRejected.Task.WaitAsync(TimeSpan.FromSeconds(5));

         var reasonList = reasons.ToList();
         await Assert.That(subscriber.TotalRejected).IsEqualTo(4);
         await Assert.That(reasonList.Any(static r => r.Contains("Duplicate", StringComparison.OrdinalIgnoreCase))).IsTrue();
         await Assert.That(reasonList.Any(static r => r.Contains("Invalid", StringComparison.OrdinalIgnoreCase))).IsTrue();
         await Assert.That(reasonList.Any(static r => r.Contains("Malformed", StringComparison.OrdinalIgnoreCase))).IsTrue();
         await Assert.That(reasonList.Any(static r => r.Contains("null", StringComparison.OrdinalIgnoreCase))).IsTrue();

         using var bridge = new MqttExternalEventBridge(subClient, serializer, new MqttPipelineOptions
         {
            NodeId = "node-echo",
            HmacSecret = secret
         });

         var ctx = new PipelineContext();
         ctx.Initialize(new InMemoryTransportContext(correlationId: "echo-corr"), 0);
         await bridge.PublishAsync("orders/created", new MqttTestEvent("SELF-1", 5m), ctx);

         var echoed = await selfDelivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await Assert.That(echoed.OrderId).IsEqualTo("SELF-1");
         await Assert.That(subscriber.TotalReceived).IsEqualTo(1);
      }
      finally
      {
         await subClient.DisconnectAsync(new DisconnectOptions());
         await pub.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task BridgeSubscriberAndRevocationSyncEnforceTopicValidationAndPostDisposeGuards()
   {
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-guards-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var client = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      await client.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("guard-c").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);
         var bridge = new MqttExternalEventBridge(client, serializer, new MqttPipelineOptions { NodeId = "n1" });
         var subscriber = new MqttEventSubscriber(client, serializer, new MqttPipelineOptions { NodeId = "n1" });
         var sync = new MqttTokenRevocationSync(client, options: new MqttPipelineOptions { NodeId = "n1" }, timeProvider: clock);

         var ctx = new PipelineContext();
         ctx.Initialize(new InMemoryTransportContext(), 0);

         await Assert.That(async () => await bridge.PublishAsync("orders/+/bad", new MqttTestEvent("A", 1m), ctx)).Throws<ArgumentException>();
         await Assert.That(async () => await bridge.PublishAsync("orders/#", new MqttTestEvent("A", 1m), ctx)).Throws<ArgumentException>();
         await Assert.That(async () => await bridge.PublishAsync("orders/\0bad", new MqttTestEvent("A", 1m), ctx)).Throws<ArgumentException>();
         await Assert.That(async () => await subscriber.SubscribeAsync<MqttTestEvent>("orders/\n", (_, _, _) => ValueTask.CompletedTask)).Throws<ArgumentException>();
         await Assert.That(async () => await subscriber.SubscribeAsync<MqttTestEvent>("orders/\0", (_, _, _) => ValueTask.CompletedTask)).Throws<ArgumentException>();

         sync.Revoke("   ", clock.GetUtcNow().AddHours(1));
         sync.Revoke("already-expired", clock.GetUtcNow().AddSeconds(-10));
         await sync.RevokeAndPublishAsync("   ", clock.GetUtcNow().AddHours(1));
         await sync.RevokeAndPublishAsync("already-expired-2", clock.GetUtcNow().AddSeconds(-10));
         await sync.FlushAsync();

         await Assert.That(sync.TotalPublished).IsEqualTo(0);

         bridge.Dispose();
         await subscriber.DisposeAsync();
         await sync.DisposeAsync();

         await Assert.That(async () => await bridge.PublishAsync("orders/ok", new MqttTestEvent("A", 1m), ctx)).Throws<ObjectDisposedException>();
         await Assert.That(async () => await subscriber.SubscribeAsync<MqttTestEvent>("orders/#", (_, _, _) => ValueTask.CompletedTask)).Throws<ObjectDisposedException>();
         await Assert.That(async () => await sync.RevokeAndPublishAsync("tok-after", clock.GetUtcNow().AddHours(1))).Throws<ObjectDisposedException>();

         sync.Revoke("tok-local-after-dispose", clock.GetUtcNow().AddHours(1));
         await Assert.That(sync.IsRevoked("tok-local-after-dispose")).IsTrue();
      }
      finally
      {
         await client.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task RevocationSyncRejectsOutOfRangeExpNestedJsonSmugglingDuplicateSigAndHandlesBurst()
   {
      const string secret = "rev-sec-hmac-secret-32-bytes!!!!";
      var keyBytes = Encoding.UTF8.GetBytes(secret);
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-rev-sec-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var pub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var sub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await pub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rsec-pub").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await sub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rsec-sub").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var rejectedCount = 0;
         var allFourRejected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

         await using var sync = new MqttTokenRevocationSync(
            sub,
            options: new MqttPipelineOptions
            {
               NodeId = "node-sub",
               HmacSecret = secret,
               MaxPendingRevocationPublishes = 16,
               OnRejectedMessage = (_, _) =>
               {
                  if (Interlocked.Increment(ref rejectedCount) >= 4)
                  {
                     allFourRejected.TrySetResult();
                  }
               }
            },
            timeProvider: clock);

         await sync.StartAsync();

         var topic = "beskar/pipelines/revocations/tok-sec";
         var topicUtf8 = Encoding.UTF8.GetBytes(topic);

         await PublishSignedAsync(pub, topicUtf8, Encoding.UTF8.GetBytes("""{"tid":"tok-sec","exp":99999999999999999}"""), keyBytes);
         await PublishSignedAsync(pub, topicUtf8, Encoding.UTF8.GetBytes("""{"tid":{"nested":"tok-sec"},"exp":4102444800}"""), keyBytes);
         await PublishSignedAsync(pub, topicUtf8, Encoding.UTF8.GetBytes("{not-valid-json"), keyBytes);

         var validBody = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{{\"tid\":\"tok-sec\",\"exp\":{clock.GetUtcNow().AddHours(1).ToUnixTimeSeconds()}}}"));
         var validSig = new byte[MqttPipelineSignature.SignatureUtf8Length];
         MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, validBody, keyBytes, validSig);

         var dupSigPub = new PublishOptions(128)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(validBody),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         };
         dupSigPub.UserProperties.Add("x-beskar-signature"u8, validSig);
         dupSigPub.UserProperties.Add("x-beskar-signature"u8, validSig);
         await pub.PublishAsync(dupSigPub);

         await allFourRejected.Task.WaitAsync(TimeSpan.FromSeconds(5));

         await Assert.That(sync.TotalRejected).IsEqualTo(4);
         await Assert.That(sync.IsRevoked("tok-sec")).IsFalse();

         var exp = clock.GetUtcNow().AddHours(1);

         for (var i = 0; i < 40; i++)
         {
            sync.Revoke(string.Create(CultureInfo.InvariantCulture, $"burst-{i}"), exp);
         }

         await sync.FlushAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

         await Assert.That(sync.IsRevoked("burst-0")).IsTrue();
         await Assert.That(sync.IsRevoked("burst-39")).IsTrue();
         await Assert.That(sync.TotalPublished + sync.TotalPublishFailures).IsEqualTo(40);

         var tildeEncoded = MqttTokenRevocationSync.EncodeTopicSegment("~already-prefixed");
         var longEncoded = MqttTokenRevocationSync.EncodeTopicSegment(new string('x', 300) + "/+#");

         await Assert.That(tildeEncoded.StartsWith("~", StringComparison.Ordinal)).IsTrue();
         await Assert.That(tildeEncoded).IsNotEqualTo("~already-prefixed");
         await Assert.That(longEncoded.StartsWith("~", StringComparison.Ordinal)).IsTrue();
         await Assert.That(longEncoded.Contains('/')).IsFalse();
      }
      finally
      {
         await sub.DisconnectAsync(new DisconnectOptions());
         await pub.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task SerializerConstructorRejectsNullAndEmptyContexts()
   {
      JsonSerializerContext[] empty = [];

      await Assert.That(() => new JsonContextMqttEventSerializer((JsonSerializerContext)null!)).Throws<ArgumentNullException>();
      await Assert.That(() => new JsonContextMqttEventSerializer((JsonSerializerContext[])null!)).Throws<ArgumentNullException>();
      await Assert.That(() => new JsonContextMqttEventSerializer(empty)).Throws<ArgumentException>();
   }

   private static async Task PublishSignedAsync(
      IMqttClient client,
      byte[] topicUtf8,
      byte[] payload,
      byte[] keyBytes)
   {
      var sig = new byte[MqttPipelineSignature.SignatureUtf8Length];
      MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, payload, keyBytes, sig);

      var opts = new PublishOptions(128)
      {
         TopicUtf8Bytes = topicUtf8,
         Payload = new ReadOnlySequence<byte>(payload),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };
      opts.UserProperties.Add("x-beskar-signature"u8, sig);

      await client.PublishAsync(opts);
   }
}
