using System.Buffers;
using System.Globalization;
using System.Text;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Protocol.Models;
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

public sealed class MqttAuditRemediationTests
{
   [Test]
   public async Task GovernanceV3BlocksRevocationExpiryShorteningAndRetainedEventPoisoningWhilePreservingLateJoinerHydration()
   {
      const string secret = "v3-governance-remediation-32byt!";
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-v3-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      MqttPublishMessage? capturedRevocation = null;
      MqttPublishMessage? capturedEvent = null;

      using var spy = broker.Events.OnPublishIntercept.Add((ctx, _) =>
      {
         if (ctx.PublishMessage.Topic.StartsWith("beskar/pipelines/revocations/", StringComparison.Ordinal) && capturedRevocation is null)
         {
            capturedRevocation = ctx.PublishMessage;
         }
         else if (ctx.PublishMessage.Topic.StartsWith("beskar/pipelines/events/", StringComparison.Ordinal) && capturedEvent is null)
         {
            capturedEvent = ctx.PublishMessage;
         }

         return ValueTask.CompletedTask;
      });

      await broker.StartAsync();

      using var governance = new MqttPipelineServerGovernance(broker, secret, timeProvider: clock);

      var clientA = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var attacker = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientC = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await clientA.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("v3-a").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await attacker.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("v3-atk").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);
         var optsA = new MqttPipelineOptions { NodeId = "node-a", HmacSecret = secret };

         await using var revA = new MqttTokenRevocationSync(clientA, options: optsA, timeProvider: clock);
         using var bridgeA = new MqttExternalEventBridge(clientA, serializer, optsA, clock);

         await revA.RevokeAndPublishAsync("tok-admin-compromised", clock.GetUtcNow().AddHours(24));

         var ctx = new PipelineContext();
         ctx.Initialize(new InMemoryTransportContext(), 0);
         await bridgeA.PublishAsync("orders/created", new MqttTestEvent("ORD-V3", 99m), ctx);

         await Assert.That(capturedRevocation).IsNotNull();
         await Assert.That(capturedEvent).IsNotNull();

         var shortenedRev = new PublishOptions(256)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes(capturedRevocation!.Topic),
            Payload = new ReadOnlySequence<byte>(capturedRevocation.Payload.ToArray()),
            QualityOfService = QualityOfServiceType.AtLeastOnce,
            Retain = true,
            MessageExpiryInterval = 1
         };
         CopyUserProperties(capturedRevocation, shortenedRev);

         var shortenRes = await attacker.PublishAsync(shortenedRev);
         await Assert.That(shortenRes.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);

         var poisonedEvent = new PublishOptions(256)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes(capturedEvent!.Topic),
            Payload = new ReadOnlySequence<byte>(capturedEvent.Payload.ToArray()),
            QualityOfService = QualityOfServiceType.AtLeastOnce,
            Retain = true
         };
         CopyUserProperties(capturedEvent, poisonedEvent);

         var poisonRes = await attacker.PublishAsync(poisonedEvent);
         await Assert.That(poisonRes.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);

         clock.Advance(TimeSpan.FromMinutes(10));

         var expiredEventReplay = new PublishOptions(256)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes(capturedEvent.Topic),
            Payload = new ReadOnlySequence<byte>(capturedEvent.Payload.ToArray()),
            QualityOfService = QualityOfServiceType.AtLeastOnce,
            Retain = false
         };
         CopyUserProperties(capturedEvent, expiredEventReplay);

         var expiredRes = await attacker.PublishAsync(expiredEventReplay);
         await Assert.That(expiredRes.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);

         await clientC.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("v3-c").WithProtocolVersion(MqttProtocolVersion.V50).Build());
         var storeC = new SignalingTokenRevocationStore(clock);
         await using var revC = new MqttTokenRevocationSync(
            clientC,
            innerStore: storeC,
            options: new MqttPipelineOptions { NodeId = "node-c", HmacSecret = secret },
            timeProvider: clock);

         await revC.StartAsync();
         await storeC.WaitForRevokedAsync("tok-admin-compromised", TimeSpan.FromSeconds(5));

         await Assert.That(revC.IsRevoked("tok-admin-compromised")).IsTrue();
         await Assert.That(governance.TotalAllowed).IsEqualTo(2);
         await Assert.That(governance.TotalBlocked).IsEqualTo(3);
      }
      finally
      {
         if (clientC.IsConnected)
         {
            await clientC.DisconnectAsync(new DisconnectOptions());
         }

         await attacker.DisconnectAsync(new DisconnectOptions());
         await clientA.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task SubscriberRejectsRetainedEventsEmptyStructPayloadsAndRollsBackNonceOnHandlerFailure()
   {
      const string secret = "sub-remediation-hmac-secret-32b!";
      var keyBytes = Encoding.UTF8.GetBytes(secret);
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-subrem-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var pub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var subClient = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await pub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("sr-pub").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await subClient.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("sr-sub").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var rejectedEmpty = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
         var rejectedRetained = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
         var redelivered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
         var attempts = 0;

         var serializer = new JsonContextMqttEventSerializer(MqttStructJsonContext.Default);
         await using var subscriber = new MqttEventSubscriber(
            subClient,
            serializer,
            new MqttPipelineOptions
            {
               NodeId = "node-sub",
               HmacSecret = secret,
               OnRejectedMessage = (_, reason) =>
               {
                  if (reason.Contains("empty", StringComparison.OrdinalIgnoreCase))
                  {
                     rejectedEmpty.TrySetResult(reason);
                  }
                  else if (reason.Contains("retained", StringComparison.OrdinalIgnoreCase))
                  {
                     rejectedRetained.TrySetResult(reason);
                  }
               }
            },
            clock);

         await using var sub = await subscriber.SubscribeAsync<MqttStructEvent>("items/#", (_, evt, _) =>
         {
            var attempt = Interlocked.Increment(ref attempts);

            if (attempt == 1)
            {
               throw new InvalidOperationException("transient-handler-failure");
            }

            redelivered.TrySetResult(evt.Value);
            return ValueTask.CompletedTask;
         });

         var topicUtf8 = Encoding.UTF8.GetBytes("beskar/pipelines/events/items/1");
         var tsUtf8 = Encoding.UTF8.GetBytes(clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));

         var emptyPub = new PublishOptions(128)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = ReadOnlySequence<byte>.Empty,
            QualityOfService = QualityOfServiceType.AtLeastOnce
         };
         emptyPub.UserProperties.Add(MqttPipelineHeaders.NodeUtf8, "node-pub"u8);
         emptyPub.UserProperties.Add(MqttPipelineHeaders.RetainUtf8, MqttPipelineHeaders.RetainFalseUtf8);
         emptyPub.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsUtf8);
         emptyPub.UserProperties.Add(MqttPipelineHeaders.NonceUtf8, "nonce-empty-struct-1"u8);
         var emptySig = new byte[MqttPipelineSignature.SignatureUtf8Length];
         MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, [], emptyPub.UserProperties, "x-beskar-signature"u8, keyBytes, emptySig);
         emptyPub.UserProperties.Add("x-beskar-signature"u8, emptySig);
         await pub.PublishAsync(emptyPub);

         await rejectedEmpty.Task.WaitAsync(TimeSpan.FromSeconds(5));

         var payload = Encoding.UTF8.GetBytes("""{"value":77}""");
         var retainedTopicUtf8 = Encoding.UTF8.GetBytes("beskar/pipelines/events/retained/1");
         var retainedPub = new PublishOptions(128)
         {
            TopicUtf8Bytes = retainedTopicUtf8,
            Payload = new ReadOnlySequence<byte>(payload),
            QualityOfService = QualityOfServiceType.AtLeastOnce,
            Retain = true
         };
         retainedPub.UserProperties.Add(MqttPipelineHeaders.NodeUtf8, "node-pub"u8);
         retainedPub.UserProperties.Add(MqttPipelineHeaders.RetainUtf8, MqttPipelineHeaders.RetainFalseUtf8);
         retainedPub.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsUtf8);
         retainedPub.UserProperties.Add(MqttPipelineHeaders.NonceUtf8, "nonce-ret-1"u8);
         var retSig = new byte[MqttPipelineSignature.SignatureUtf8Length];
         MqttPipelineSignature.WriteSignatureUtf8(retainedTopicUtf8, payload, retainedPub.UserProperties, "x-beskar-signature"u8, keyBytes, retSig);
         retainedPub.UserProperties.Add("x-beskar-signature"u8, retSig);
         await pub.PublishAsync(retainedPub);

         await using var lateRetainedSub = await subscriber.SubscribeAsync<MqttStructEvent>("retained/#", (_, _, _) => ValueTask.CompletedTask);
         await rejectedRetained.Task.WaitAsync(TimeSpan.FromSeconds(5));

         var qos1Pub = new PublishOptions(128)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(payload),
            QualityOfService = QualityOfServiceType.AtLeastOnce,
            Retain = false
         };
         qos1Pub.UserProperties.Add(MqttPipelineHeaders.NodeUtf8, "node-pub"u8);
         qos1Pub.UserProperties.Add(MqttPipelineHeaders.RetainUtf8, MqttPipelineHeaders.RetainFalseUtf8);
         qos1Pub.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsUtf8);
         qos1Pub.UserProperties.Add(MqttPipelineHeaders.NonceUtf8, "nonce-redeliver-1"u8);
         var qosSig = new byte[MqttPipelineSignature.SignatureUtf8Length];
         MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, payload, qos1Pub.UserProperties, "x-beskar-signature"u8, keyBytes, qosSig);
         qos1Pub.UserProperties.Add("x-beskar-signature"u8, qosSig);

         await pub.PublishAsync(qos1Pub);
         await pub.PublishAsync(qos1Pub);

         var value = await redelivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await Assert.That(value).IsEqualTo(77);
         await Assert.That(attempts).IsEqualTo(2);
      }
      finally
      {
         await subClient.DisconnectAsync(new DisconnectOptions());
         await pub.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task NonceCacheConcurrentExpiryPruneDoesNotRejectValidArrivals()
   {
      var clock = new MqttTestClock();
      var cache = new MqttEventNonceCache(16, clock);
      var initialExp = clock.GetUtcNow().AddSeconds(10).ToUnixTimeSeconds();

      for (var i = 0; i < 16; i++)
      {
         await Assert.That(cache.TryTrack(string.Create(CultureInfo.InvariantCulture, $"old-{i}"), initialExp)).IsTrue();
      }

      clock.Advance(TimeSpan.FromSeconds(20));
      var nextExp = clock.GetUtcNow().AddSeconds(60).ToUnixTimeSeconds();
      var gate = new Barrier(8);

      var tasks = Enumerable.Range(0, 8)
         .Select(i => Task.Run(() =>
         {
            gate.SignalAndWait();
            return cache.TryTrack(string.Create(CultureInfo.InvariantCulture, $"fresh-{i}"), nextExp);
         }))
         .ToArray();

      var results = await Task.WhenAll(tasks);

      for (var i = 0; i < results.Length; i++)
      {
         await Assert.That(results[i]).IsTrue();
      }
   }

   [Test]
   public async Task RevocationSyncResubscribesAfterClientReconnectAndValidatesSignatureHeaderName()
   {
      const string secret = "reconnect-sync-hmac-secret-32b!!";
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-reconn-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var clientA = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientB = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await clientA.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rc-a").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await clientB.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rc-b").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);
         var badOpts = new MqttPipelineOptions { NodeId = "n1", SignatureHeaderName = "pipeline.node" };

         await Assert.That(() => new MqttExternalEventBridge(clientA, serializer, badOpts)).Throws<ArgumentException>();
         await Assert.That(() => new MqttEventSubscriber(clientA, serializer, badOpts)).Throws<ArgumentException>();
         await Assert.That(() => new MqttTokenRevocationSync(clientA, options: badOpts)).Throws<ArgumentException>();
         await Assert.That(() => new MqttPipelineServerGovernance(broker, secret, signatureHeaderName: "pipeline.ts")).Throws<ArgumentException>();

         var storeB = new SignalingTokenRevocationStore(clock);
         await using var syncA = new MqttTokenRevocationSync(
            clientA,
            options: new MqttPipelineOptions { NodeId = "rc-node-a", HmacSecret = secret },
            timeProvider: clock);
         await using var syncB = new MqttTokenRevocationSync(
            clientB,
            innerStore: storeB,
            options: new MqttPipelineOptions { NodeId = "rc-node-b", HmacSecret = secret },
            timeProvider: clock);

         await syncA.StartAsync();
         await syncB.StartAsync();

         await clientB.DisconnectAsync(new DisconnectOptions());

         await syncA.RevokeAndPublishAsync("tok-while-offline", clock.GetUtcNow().AddHours(2));

         await clientB.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rc-b").WithProtocolVersion(MqttProtocolVersion.V50).Build());

         await storeB.WaitForRevokedAsync("tok-while-offline", TimeSpan.FromSeconds(5));
         await Assert.That(syncB.IsRevoked("tok-while-offline")).IsTrue();
      }
      finally
      {
         if (clientB.IsConnected)
         {
            await clientB.DisconnectAsync(new DisconnectOptions());
         }

         if (clientA.IsConnected)
         {
            await clientA.DisconnectAsync(new DisconnectOptions());
         }

         await broker.StopAsync();
      }
   }

   private static void CopyUserProperties(MqttPublishMessage source, PublishOptions target)
   {
      var enumerator = source.UserProperties.GetDirectEnumerator();

      while (enumerator.MoveNext())
      {
         if (enumerator.Current.Identifier != PropertyIdentifier.UserProperty)
         {
            continue;
         }

         var prop = enumerator.Current.AsUserProperty();
         target.UserProperties.Add(prop.KeyBytes.ToArray(), prop.ValueBytes.ToArray());
      }
   }
}
