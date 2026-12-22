using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Memory.Extensions;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Mqtt.Bridge;
using Beskar.Pipelines.Mqtt.Internal;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Revocation;
using Beskar.Pipelines.Mqtt.Security;
using Beskar.Pipelines.Mqtt.Serialization;
using Beskar.Pipelines.Mqtt.Server;
using Beskar.Pipelines.Mqtt.Tests.Fixtures;
using Beskar.Pipelines.Transports;

namespace Beskar.Pipelines.Mqtt.Tests.Suites;

public sealed class MqttHardeningAndConcurrencyTests
{
   [Test]
   public async Task GovernanceAndSubscriberRejectTamperedAddedOrStrippedUserPropertiesAndAcceptReorderedProperties()
   {
      const string secret = "canonical-user-prop-hmac-secret!";
      var keyBytes = Encoding.UTF8.GetBytes(secret);
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-uprop-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var governance = new MqttPipelineServerGovernance(broker, secret, timeProvider: clock);
      var pub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var subClient = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await pub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("up-pub").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await subClient.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("up-sub").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var delivered = new TaskCompletionSource<MqttEventEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
         var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);

         await using var subscriber = new MqttEventSubscriber(
            subClient,
            serializer,
            new MqttPipelineOptions
            {
               NodeId = "sub-node",
               HmacSecret = secret
            },
            clock);

         await using var handle = await subscriber.SubscribeAsync<MqttTestEvent>("orders/#", (env, _, _) =>
         {
            delivered.TrySetResult(env);
            return ValueTask.CompletedTask;
         });

         const string topic = "beskar/pipelines/events/orders/created";
         var topicUtf8 = Encoding.UTF8.GetBytes(topic);
         var payload = Encoding.UTF8.GetBytes("""{"orderId":"UP-1","amount":42}""");
         var tsUtf8 = Encoding.UTF8.GetBytes(clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
         var nonceUtf8 = "nonce-canonical-order-01"u8.ToArray();

         var baseline = new PublishOptions(256)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(payload),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         };
         baseline.UserProperties.Add(MqttPipelineHeaders.NodeUtf8, "node-a"u8);
         baseline.UserProperties.Add(MqttPipelineHeaders.TenantIdUtf8, "tenant-a"u8);
         baseline.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsUtf8);
         baseline.UserProperties.Add(MqttPipelineHeaders.NonceUtf8, nonceUtf8);

         var validSig = new byte[MqttPipelineSignature.SignatureUtf8Length];
         MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, payload, baseline.UserProperties, "x-beskar-signature"u8, keyBytes, validSig);

         var tamperedTenant = new PublishOptions(256)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(payload),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         };
         tamperedTenant.UserProperties.Add(MqttPipelineHeaders.NodeUtf8, "node-a"u8);
         tamperedTenant.UserProperties.Add(MqttPipelineHeaders.TenantIdUtf8, "tenant-victim"u8);
         tamperedTenant.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsUtf8);
         tamperedTenant.UserProperties.Add(MqttPipelineHeaders.NonceUtf8, nonceUtf8);
         tamperedTenant.UserProperties.Add("x-beskar-signature"u8, validSig);

         var strippedNode = new PublishOptions(256)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(payload),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         };
         strippedNode.UserProperties.Add(MqttPipelineHeaders.TenantIdUtf8, "tenant-a"u8);
         strippedNode.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsUtf8);
         strippedNode.UserProperties.Add(MqttPipelineHeaders.NonceUtf8, nonceUtf8);
         strippedNode.UserProperties.Add("x-beskar-signature"u8, validSig);

         var injectedExtra = new PublishOptions(256)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(payload),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         };
         injectedExtra.UserProperties.Add(MqttPipelineHeaders.NodeUtf8, "node-a"u8);
         injectedExtra.UserProperties.Add(MqttPipelineHeaders.TenantIdUtf8, "tenant-a"u8);
         injectedExtra.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsUtf8);
         injectedExtra.UserProperties.Add(MqttPipelineHeaders.NonceUtf8, nonceUtf8);
         injectedExtra.UserProperties.Add("x-injected"u8, "evil"u8);
         injectedExtra.UserProperties.Add("x-beskar-signature"u8, validSig);

         var resTampered = await pub.PublishAsync(tamperedTenant);
         var resStripped = await pub.PublishAsync(strippedNode);
         var resInjected = await pub.PublishAsync(injectedExtra);

         await Assert.That(resTampered.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);
         await Assert.That(resStripped.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);
         await Assert.That(resInjected.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);
         await Assert.That(governance.TotalBlocked).IsEqualTo(3);

         var reordered = new PublishOptions(256)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(payload),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         };
         reordered.UserProperties.Add(MqttPipelineHeaders.NonceUtf8, nonceUtf8);
         reordered.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, tsUtf8);
         reordered.UserProperties.Add(MqttPipelineHeaders.TenantIdUtf8, "tenant-a"u8);
         reordered.UserProperties.Add(MqttPipelineHeaders.NodeUtf8, "node-a"u8);
         reordered.UserProperties.Add("x-beskar-signature"u8, validSig);

         var resReordered = await pub.PublishAsync(reordered);
         await Assert.That(resReordered.Success.ReasonCode).IsEqualTo(PubAckReasonCode.Success);

         var env = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await Assert.That(env.TenantId).IsEqualTo("tenant-a");
         await Assert.That(env.OriginNodeId).IsEqualTo("node-a");

         governance.Dispose();

         var subTamperedRejected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
         await using var subscriberDirect = new MqttEventSubscriber(
            subClient,
            serializer,
            new MqttPipelineOptions
            {
               NodeId = "sub-node-direct",
               HmacSecret = secret,
               OnRejectedMessage = (_, reason) => subTamperedRejected.TrySetResult(reason)
            },
            clock);

         await using var handleDirect = await subscriberDirect.SubscribeAsync<MqttTestEvent>("orders/#", (_, _, _) => ValueTask.CompletedTask);

         await pub.PublishAsync(tamperedTenant);
         var directReason = await subTamperedRejected.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await Assert.That(directReason.Contains("Invalid HMAC", StringComparison.OrdinalIgnoreCase)).IsTrue();
      }
      finally
      {
         governance.Dispose();
         await subClient.DisconnectAsync(new DisconnectOptions());
         await pub.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task SubscriberRejectsReplayedNonceExpiredTimestampFutureSkewAndMissingReplayHeaders()
   {
      const string secret = "replay-defense-hmac-secret-32b!!";
      var keyBytes = Encoding.UTF8.GetBytes(secret);
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-replay-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var pub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var subClient = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await pub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rep-pub").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await subClient.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rep-sub").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var replayedSeen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
         var expiredOrFutureCount = 0;
         var bothWindowErrorsSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
         var missingTsSeen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
         var deliveredSub1 = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
         var deliveredSub2 = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
         var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);

         await using var subscriber = new MqttEventSubscriber(
            subClient,
            serializer,
            new MqttPipelineOptions
            {
               NodeId = "sub-replay",
               HmacSecret = secret,
               MaxEventAge = TimeSpan.FromMinutes(2),
               MaxClockSkew = TimeSpan.FromSeconds(15),
               OnRejectedMessage = (_, reason) =>
               {
                  if (reason.Contains("Replayed", StringComparison.OrdinalIgnoreCase))
                  {
                     replayedSeen.TrySetResult(reason);
                  }
                  else if (reason.Contains("replay window", StringComparison.OrdinalIgnoreCase))
                  {
                     if (Interlocked.Increment(ref expiredOrFutureCount) >= 2)
                     {
                        bothWindowErrorsSeen.TrySetResult();
                     }
                  }
                  else if (reason.Contains("Missing required event timestamp", StringComparison.OrdinalIgnoreCase))
                  {
                     missingTsSeen.TrySetResult(reason);
                  }
               }
            },
            clock);

         await using var sub1 = await subscriber.SubscribeAsync<MqttTestEvent>("orders/#", (_, evt, _) =>
         {
            deliveredSub1.TrySetResult(evt.OrderId);
            return ValueTask.CompletedTask;
         });

         await using var sub2 = await subscriber.SubscribeRawAsync("orders/created", (_, _, _) =>
         {
            deliveredSub2.TrySetResult("raw");
            return ValueTask.CompletedTask;
         });

         const string topic = "beskar/pipelines/events/orders/created";
         var topicUtf8 = Encoding.UTF8.GetBytes(topic);
         var payload = Encoding.UTF8.GetBytes("""{"orderId":"REP-1","amount":10}""");
         var nowUnix = clock.GetUtcNow().ToUnixTimeSeconds();

         var validPacket = BuildSignedEvent(topicUtf8, payload, keyBytes, "node-pub", nowUnix, "nonce-unique-1");
         await pub.PublishAsync(validPacket);

         await Assert.That(await deliveredSub1.Task.WaitAsync(TimeSpan.FromSeconds(5))).IsEqualTo("REP-1");
         await Assert.That(await deliveredSub2.Task.WaitAsync(TimeSpan.FromSeconds(5))).IsEqualTo("raw");

         await pub.PublishAsync(validPacket);

         var expiredPacket = BuildSignedEvent(topicUtf8, payload, keyBytes, "node-pub", nowUnix - 300, "nonce-expired-1");
         await pub.PublishAsync(expiredPacket);

         var futurePacket = BuildSignedEvent(topicUtf8, payload, keyBytes, "node-pub", nowUnix + 120, "nonce-future-1");
         await pub.PublishAsync(futurePacket);

         var missingHeaders = new PublishOptions(128)
         {
            TopicUtf8Bytes = topicUtf8,
            Payload = new ReadOnlySequence<byte>(payload),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         };
         var missingSig = new byte[MqttPipelineSignature.SignatureUtf8Length];
         MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, payload, missingHeaders.UserProperties, "x-beskar-signature"u8, keyBytes, missingSig);
         missingHeaders.UserProperties.Add("x-beskar-signature"u8, missingSig);
         await pub.PublishAsync(missingHeaders);

         await replayedSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await bothWindowErrorsSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await missingTsSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));

         await Assert.That(subscriber.TotalReceived).IsEqualTo(2);
      }
      finally
      {
         await subClient.DisconnectAsync(new DisconnectOptions());
         await pub.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task NonceCacheFailsClosedUnderActiveSaturationAndRecoversAfterExpiry()
   {
      var clock = new MqttTestClock();
      var cache = new MqttEventNonceCache(16, clock);
      var exp = clock.GetUtcNow().AddSeconds(60).ToUnixTimeSeconds();

      for (var i = 0; i < 16; i++)
      {
         await Assert.That(cache.TryTrack(string.Create(CultureInfo.InvariantCulture, $"k-{i}"), exp)).IsTrue();
      }

      await Assert.That(cache.TryTrack("k-overflow", exp)).IsFalse();
      await Assert.That(cache.TryTrack("k-0", exp)).IsFalse();

      clock.Advance(TimeSpan.FromSeconds(61));

      var nextExp = clock.GetUtcNow().AddSeconds(60).ToUnixTimeSeconds();
      await Assert.That(cache.TryTrack("k-after-prune", nextExp)).IsTrue();
   }

   [Test]
   public async Task RestartedNodeWithSameNodeIdHydratesOwnRetainedRevocations()
   {
      const string secret = "restart-hydration-hmac-secret-32";
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-restart-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var clientRun1 = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientRun2 = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await clientRun1.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("stable-node-1-a").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         await using (var syncRun1 = new MqttTokenRevocationSync(
            clientRun1,
            options: new MqttPipelineOptions
            {
               NodeId = "stable-node-1",
               HmacSecret = secret
            },
            timeProvider: clock))
         {
            await syncRun1.StartAsync();
            await syncRun1.RevokeAndPublishAsync("tok-own-1", clock.GetUtcNow().AddHours(1));
            await syncRun1.RevokeAndPublishAsync("tok-own-2", clock.GetUtcNow().AddHours(2));
         }

         await clientRun1.DisconnectAsync(new DisconnectOptions());

         await clientRun2.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("stable-node-1-b").WithProtocolVersion(MqttProtocolVersion.V50).Build());
         var restartedStore = new SignalingTokenRevocationStore(clock);

         await using var syncRun2 = new MqttTokenRevocationSync(
            clientRun2,
            innerStore: restartedStore,
            options: new MqttPipelineOptions
            {
               NodeId = "stable-node-1",
               HmacSecret = secret
            },
            timeProvider: clock);

         await syncRun2.StartAsync();

         await restartedStore.WaitForRevokedAsync("tok-own-1", TimeSpan.FromSeconds(5));
         await restartedStore.WaitForRevokedAsync("tok-own-2", TimeSpan.FromSeconds(5));

         await Assert.That(syncRun2.IsRevoked("tok-own-1")).IsTrue();
         await Assert.That(syncRun2.IsRevoked("tok-own-2")).IsTrue();
      }
      finally
      {
         if (clientRun2.IsConnected)
         {
            await clientRun2.DisconnectAsync(new DisconnectOptions());
         }

         if (clientRun1.IsConnected)
         {
            await clientRun1.DisconnectAsync(new DisconnectOptions());
         }

         await broker.StopAsync();
      }
   }

   [Test]
   public async Task KeyRotationAcceptsPreviousSecretsAcrossGovernanceSubscriberAndRevocationSync()
   {
      const string oldSecret = "old-mqtt-rotation-secret-32bytes";
      const string newSecret = "new-mqtt-rotation-secret-32bytes";
      const string wrongSecret = "bad-mqtt-rotation-secret-32bytes";

      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-rot-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var govOptions = new MqttPipelineOptions
      {
         HmacSecret = newSecret,
         PreviousHmacSecrets = [oldSecret]
      };

      using var governance = new MqttPipelineServerGovernance(broker, govOptions, clock);

      var clientOld = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientNew = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientWrong = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientSub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await clientOld.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rot-old").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await clientNew.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rot-new").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await clientWrong.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rot-wrong").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await clientSub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rot-sub").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);
         var receivedOrders = new ConcurrentQueue<string>();
         var bothReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

         var subOptions = new MqttPipelineOptions
         {
            NodeId = "node-sub",
            HmacSecretBytes = Encoding.UTF8.GetBytes(newSecret),
            PreviousHmacSecretBytes = [Encoding.UTF8.GetBytes(oldSecret)]
         };

         await using var subscriber = new MqttEventSubscriber(clientSub, serializer, subOptions, clock);
         var revStoreSub = new SignalingTokenRevocationStore(clock);
         await using var revSyncSub = new MqttTokenRevocationSync(clientSub, innerStore: revStoreSub, options: subOptions, timeProvider: clock);
         await revSyncSub.StartAsync();

         await using var subHandle = await subscriber.SubscribeAsync<MqttTestEvent>("orders/#", (_, evt, _) =>
         {
            receivedOrders.Enqueue(evt.OrderId);

            if (receivedOrders.Count >= 2)
            {
               bothReceived.TrySetResult();
            }

            return ValueTask.CompletedTask;
         });

         using var bridgeOld = new MqttExternalEventBridge(clientOld, serializer, new MqttPipelineOptions { NodeId = "node-old", HmacSecret = oldSecret }, clock);
         using var bridgeNew = new MqttExternalEventBridge(clientNew, serializer, new MqttPipelineOptions { NodeId = "node-new", HmacSecret = newSecret }, clock);
         using var bridgeWrong = new MqttExternalEventBridge(clientWrong, serializer, new MqttPipelineOptions { NodeId = "node-wrong", HmacSecret = wrongSecret }, clock);
         await using var revSyncOld = new MqttTokenRevocationSync(clientOld, options: new MqttPipelineOptions { NodeId = "node-old", HmacSecret = oldSecret }, timeProvider: clock);

         var ctx = new PipelineContext();
         ctx.Initialize(new InMemoryTransportContext(), 0);

         await bridgeOld.PublishAsync("orders/created", new MqttTestEvent("OLD-KEY-1", 1m), ctx);
         await bridgeNew.PublishAsync("orders/created", new MqttTestEvent("NEW-KEY-2", 2m), ctx);
         await Assert.That(async () => await bridgeWrong.PublishAsync("orders/created", new MqttTestEvent("WRONG-3", 3m), ctx))
            .Throws<InvalidOperationException>();

         await revSyncOld.RevokeAndPublishAsync("tok-rotated-old", clock.GetUtcNow().AddHours(1));

         await bothReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await revStoreSub.WaitForRevokedAsync("tok-rotated-old", TimeSpan.FromSeconds(5));

         await Assert.That(receivedOrders.Contains("OLD-KEY-1")).IsTrue();
         await Assert.That(receivedOrders.Contains("NEW-KEY-2")).IsTrue();
         await Assert.That(revSyncSub.IsRevoked("tok-rotated-old")).IsTrue();
         await Assert.That(governance.TotalAllowed).IsEqualTo(3);
         await Assert.That(governance.TotalBlocked).IsEqualTo(1);
      }
      finally
      {
         await clientSub.DisconnectAsync(new DisconnectOptions());
         await clientWrong.DisconnectAsync(new DisconnectOptions());
         await clientNew.DisconnectAsync(new DisconnectOptions());
         await clientOld.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task ShortOrWhitespaceSecretsAndOrphanedPreviousSecretsThrowConsistently()
   {
      var endPoint = new MemoryEndPoint($"beskar-pipe-secval-{Guid.NewGuid():N}");
      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      var client = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);

      var shortOpts = new MqttPipelineOptions { HmacSecret = "too-short" };
      var whitespaceOpts = new MqttPipelineOptions { HmacSecret = "                                " };
      var shortPrevOpts = new MqttPipelineOptions
      {
         HmacSecret = "valid-32-byte-primary-secret-key",
         PreviousHmacSecrets = ["short"]
      };
      var orphanPrevOpts = new MqttPipelineOptions
      {
         PreviousHmacSecrets = ["valid-32-byte-previous-secret!!!"]
      };

      await Assert.That(() => new MqttExternalEventBridge(client, serializer, shortOpts)).Throws<ArgumentException>();
      await Assert.That(() => new MqttEventSubscriber(client, serializer, shortOpts)).Throws<ArgumentException>();
      await Assert.That(() => new MqttTokenRevocationSync(client, options: shortOpts)).Throws<ArgumentException>();
      await Assert.That(() => new MqttPipelineServerGovernance(broker, "too-short")).Throws<ArgumentException>();

      await Assert.That(() => new MqttExternalEventBridge(client, serializer, whitespaceOpts)).Throws<ArgumentException>();
      await Assert.That(() => new MqttEventSubscriber(client, serializer, shortPrevOpts)).Throws<ArgumentException>();
      await Assert.That(() => new MqttTokenRevocationSync(client, options: orphanPrevOpts)).Throws<ArgumentException>();
      await Assert.That(() => new MqttPipelineServerGovernance(broker, new MqttPipelineOptions())).Throws<ArgumentException>();
      await Assert.That(() => new MqttPipelineServerGovernance(broker, "valid-32-byte-primary-secret-key", ["short"])).Throws<ArgumentException>();
   }

   [Test]
   public async Task MaxPayloadBytesIsEnforcedAcrossBridgeGovernanceSubscriberAndRevocationSync()
   {
      const string secret = "payload-limit-hmac-secret-32byte";
      var keyBytes = Encoding.UTF8.GetBytes(secret);
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-maxpay-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var govOptions = new MqttPipelineOptions
      {
         HmacSecret = secret,
         MaxPayloadBytes = 64
      };

      var governance = new MqttPipelineServerGovernance(broker, govOptions);
      var pub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var sub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await pub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("mp-pub").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await sub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("mp-sub").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);
         using var smallBridge = new MqttExternalEventBridge(pub, serializer, new MqttPipelineOptions { NodeId = "n-small", MaxPayloadBytes = 32 }, clock);

         var ctx = new PipelineContext();
         ctx.Initialize(new InMemoryTransportContext(), 0);

         await Assert.That(async () => await smallBridge.PublishAsync("orders/created", new MqttTestEvent(new string('X', 100), 1m), ctx))
            .Throws<InvalidOperationException>();

         var topicUtf8 = Encoding.UTF8.GetBytes("beskar/pipelines/events/orders/created");
         var oversizedPayload = Encoding.UTF8.GetBytes(new string('A', 128));
         var oversizedPub = BuildSignedEvent(topicUtf8, oversizedPayload, keyBytes, "node-a", clock.GetUtcNow().ToUnixTimeSeconds(), "nonce-big-1");

         var govRes = await pub.PublishAsync(oversizedPub);
         await Assert.That(govRes.Success.ReasonCode).IsEqualTo(PubAckReasonCode.QuotaExceeded);

         governance.Dispose();

         var subRejected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
         await using var subscriber = new MqttEventSubscriber(
            sub,
            serializer,
            new MqttPipelineOptions
            {
               NodeId = "n-sub-limit",
               HmacSecret = secret,
               MaxPayloadBytes = 64,
               OnRejectedMessage = (_, reason) => subRejected.TrySetResult(reason)
            },
            clock);

         await using var subHandle = await subscriber.SubscribeAsync<MqttTestEvent>("orders/#", (_, _, _) => ValueTask.CompletedTask);

         await pub.PublishAsync(oversizedPub);
         var subReason = await subRejected.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await Assert.That(subReason.Contains("MaxPayloadBytes", StringComparison.OrdinalIgnoreCase)).IsTrue();

         var revRejected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
         await using var revSync = new MqttTokenRevocationSync(
            sub,
            options: new MqttPipelineOptions
            {
               NodeId = "n-rev-limit",
               MaxPayloadBytes = 32,
               OnRejectedMessage = (_, reason) => revRejected.TrySetResult(reason)
            },
            timeProvider: clock);

         await revSync.StartAsync();

         await pub.PublishAsync(new PublishOptions(128)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/pipelines/revocations/tok-big"),
            Payload = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(new string('B', 64))),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         });

         var revReason = await revRejected.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await Assert.That(revReason.Contains("MaxPayloadBytes", StringComparison.OrdinalIgnoreCase)).IsTrue();
      }
      finally
      {
         governance.Dispose();
         await sub.DisconnectAsync(new DisconnectOptions());
         await pub.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task ThrowingCallbacksNeverKillRevocationPumpAndTrailingJsonIsRejected()
   {
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-cb-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var governance = new MqttPipelineServerGovernance(broker, "block-callback-secret-32-bytes!!");
      var clientA = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientB = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await clientA.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("cb-a").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await clientB.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("cb-b").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var bgCallbackInvoked = 0;

         await using var syncA = new MqttTokenRevocationSync(
            clientA,
            options: new MqttPipelineOptions
            {
               NodeId = "cb-node-a",
               MaxRevocationPublishRetries = 0,
               RevocationRetryBaseDelay = TimeSpan.Zero,
               OnBackgroundPublishError = (_, _) =>
               {
                  Interlocked.Increment(ref bgCallbackInvoked);
                  throw new InvalidOperationException("User callback failed.");
               }
            },
            timeProvider: clock);

         syncA.Revoke("tok-fail-cb", clock.GetUtcNow().AddHours(1));
         await syncA.FlushAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

         await Assert.That(Volatile.Read(ref bgCallbackInvoked)).IsEqualTo(1);
         await Assert.That(syncA.TotalPublishFailures).IsEqualTo(1);

         governance.Dispose();

         var storeB = new SignalingTokenRevocationStore(clock);
         var rejectedSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

         await using var syncB = new MqttTokenRevocationSync(
            clientB,
            innerStore: storeB,
            options: new MqttPipelineOptions
            {
               NodeId = "cb-node-b",
               OnRejectedMessage = (_, _) =>
               {
                  rejectedSeen.TrySetResult();
                  throw new InvalidOperationException("Rejection callback failed.");
               }
            },
            timeProvider: clock);

         await syncB.StartAsync();

         var trailingGarbage = Encoding.UTF8.GetBytes(
            string.Create(
               CultureInfo.InvariantCulture,
               $"{{\"tid\":\"tok-trail\",\"exp\":{clock.GetUtcNow().AddHours(1).ToUnixTimeSeconds()}}} trailing"));

         await clientA.PublishAsync(new PublishOptions(128)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/pipelines/revocations/tok-trail"),
            Payload = new ReadOnlySequence<byte>(trailingGarbage),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         });

         await rejectedSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await Assert.That(syncB.IsRevoked("tok-trail")).IsFalse();
         await Assert.That(syncB.TotalRejected).IsEqualTo(1);

         syncA.Revoke("tok-after-cb-throw", clock.GetUtcNow().AddHours(1));
         await syncA.FlushAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
         await storeB.WaitForRevokedAsync("tok-after-cb-throw", TimeSpan.FromSeconds(5));

         await Assert.That(syncA.TotalPublished).IsEqualTo(1);
         await Assert.That(syncB.IsRevoked("tok-after-cb-throw")).IsTrue();
      }
      finally
      {
         governance.Dispose();
         await clientB.DisconnectAsync(new DisconnectOptions());
         await clientA.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task ConcurrentRevokeAndFlushAndStartDisposeAreRaceFree()
   {
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-race-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var client = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      await client.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("race-c").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         await using var sync = new MqttTokenRevocationSync(
            client,
            options: new MqttPipelineOptions
            {
               NodeId = "race-node",
               MaxPendingRevocationPublishes = 256
            },
            timeProvider: clock);

         var exp = clock.GetUtcNow().AddHours(1);
         var tasks = new Task[4];

         for (var w = 0; w < tasks.Length; w++)
         {
            var workerId = w;
            tasks[w] = Task.Run(async () =>
            {
               for (var i = 0; i < 20; i++)
               {
                  sync.Revoke(string.Create(CultureInfo.InvariantCulture, $"race-{workerId}-{i}"), exp);

                  if (i % 5 == 0)
                  {
                     await sync.FlushAsync();
                  }
               }
            });
         }

         await Task.WhenAll(tasks);
         await sync.FlushAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

         await Assert.That(sync.TotalPublished + sync.TotalPublishFailures).IsEqualTo(80);

         var startTask = sync.StartAsync().AsTask();
         var disposeTask = sync.DisposeAsync().AsTask();

         try
         {
            await Task.WhenAll(startTask, disposeTask);
         }
         catch (ObjectDisposedException)
         {
         }

         await Assert.That(async () => await sync.StartAsync()).Throws<ObjectDisposedException>();
      }
      finally
      {
         await client.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   [Arguments("a/#/b")]
   [Arguments("orders#")]
   [Arguments("a/b#")]
   [Arguments("##")]
   [Arguments("a+b")]
   [Arguments("orders+")]
   [Arguments("+orders")]
   [Arguments("/")]
   [Arguments("///")]
   [Arguments("orders/\0")]
   [Arguments("orders/\n")]
   public async Task SubscriberRejectsInvalidMqtt5WildcardTopicFilters(string badFilter)
   {
      var client = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);
      await using var subscriber = new MqttEventSubscriber(client, serializer);

      await Assert.That(async () => await subscriber.SubscribeAsync<MqttTestEvent>(badFilter, (_, _, _) => ValueTask.CompletedTask))
         .Throws<ArgumentException>();
   }

   [Test]
   public async Task SubscriberTrimsTrailingSlashSymmetricallyAndCatchesCustomSerializerExceptions()
   {
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-trim-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var pub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var sub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await pub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("tr-pub").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await sub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("tr-sub").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);
         var delivered = new TaskCompletionSource<MqttTestEvent>(TaskCreationOptions.RunContinuationsAsynchronously);

         await using var subscriber = new MqttEventSubscriber(sub, serializer, new MqttPipelineOptions { NodeId = "tr-sub" }, clock);
         await using var handle = await subscriber.SubscribeAsync<MqttTestEvent>("/orders/created/", (_, evt, _) =>
         {
            delivered.TrySetResult(evt);
            return ValueTask.CompletedTask;
         });

         using var bridge = new MqttExternalEventBridge(pub, serializer, new MqttPipelineOptions { NodeId = "tr-pub" }, clock);
         var ctx = new PipelineContext();
         ctx.Initialize(new InMemoryTransportContext(), 0);

         await bridge.PublishAsync("orders/created", new MqttTestEvent("TRIM-1", 7m), ctx);
         var evt = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await Assert.That(evt.OrderId).IsEqualTo("TRIM-1");

         var customRejected = new ConcurrentQueue<string>();
         var twoCustomRejected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
         var throwFormat = true;
         var throwingSerializer = new ThrowingMqttEventSerializer(() =>
         {
            if (throwFormat)
            {
               throwFormat = false;
               return new FormatException("bad binary format");
            }

            return new InvalidDataException("corrupt frame");
         });

         await using var customSub = new MqttEventSubscriber(
            sub,
            throwingSerializer,
            new MqttPipelineOptions
            {
               NodeId = "tr-custom",
               TopicPrefix = "beskar/custom",
               OnRejectedMessage = (_, reason) =>
               {
                  customRejected.Enqueue(reason);

                  if (customRejected.Count >= 2)
                  {
                     twoCustomRejected.TrySetResult();
                  }
               }
            },
            clock);

         await using var customHandle = await customSub.SubscribeAsync<MqttTestEvent>("items/+/updated", (_, _, _) => ValueTask.CompletedTask);

         await pub.PublishAsync(new PublishOptions(64)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/custom/events/items/1/updated"),
            Payload = new ReadOnlySequence<byte>([1, 2, 3]),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         });

         await pub.PublishAsync(new PublishOptions(64)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/custom/events/items/2/updated"),
            Payload = new ReadOnlySequence<byte>([4, 5, 6]),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         });

         await twoCustomRejected.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await Assert.That(customSub.TotalRejected).IsEqualTo(2);
      }
      finally
      {
         await sub.DisconnectAsync(new DisconnectOptions());
         await pub.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task SerializerForwardsCustomEncoderAndBufferWriterAndOptionsEnforceHardeningInvariants()
   {
      var relaxed = new JsonContextMqttEventSerializer(RelaxedEncoderJsonContext.CreateRelaxed());

      using (var writer = new PooledByteBufferWriter(64, maxCapacity: 128))
      {
         relaxed.Serialize(new MqttTestEvent("A+B", 1m), writer);
         var json = Encoding.UTF8.GetString(writer.WrittenSpan);

         await Assert.That(json.Contains("A+B", StringComparison.Ordinal)).IsTrue();
         await Assert.That(json.Contains("\\u002B", StringComparison.Ordinal)).IsFalse();

         await Assert.That(() => writer.GetSpan(-1)).Throws<ArgumentOutOfRangeException>();
         await Assert.That(() => writer.Advance(-1)).Throws<ArgumentOutOfRangeException>();
         await Assert.That(() => writer.Advance(129)).Throws<InvalidOperationException>();
         await Assert.That(() => writer.GetSpan(5000)).Throws<InvalidOperationException>();
      }

      var disposedWriter = new PooledByteBufferWriter(64);
      disposedWriter.Dispose();

      await Assert.That(() => _ = disposedWriter.WrittenSpan.Length).Throws<ObjectDisposedException>();
      await Assert.That(() => _ = disposedWriter.WrittenMemory.Length).Throws<ObjectDisposedException>();
      await Assert.That(() => disposedWriter.GetSpan(1)).Throws<ObjectDisposedException>();
      await Assert.That(() => disposedWriter.GetMemory(1)).Throws<ObjectDisposedException>();
      await Assert.That(() => disposedWriter.Advance(0)).Throws<ObjectDisposedException>();

      var defaultOpts = new MqttPipelineOptions();
      await Assert.That(defaultOpts.NodeId.Length).IsEqualTo(32);

      var key = Encoding.UTF8.GetBytes("null-topic-check-secret-32bytes!");
      var sig = new byte[MqttPipelineSignature.SignatureUtf8Length];
      MqttPipelineSignature.WriteSignatureUtf8("a\0b"u8, "p"u8, key, sig);
      await Assert.That(MqttPipelineSignature.VerifySignature("a\0b".AsSpan(), "p"u8, sig, key)).IsFalse();
   }

   [Test]
   public async Task RevocationSyncWithRetainRevocationsFalsePropagatesLiveWithoutHydratingLateJoiners()
   {
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-noretain-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      bool? observedRetain = null;
      using var interceptor = broker.Events.OnPublishIntercept.Add((ctx, _) =>
      {
         if (ctx.PublishMessage.Topic.StartsWith("beskar/noretain/revocations/", StringComparison.Ordinal))
         {
            observedRetain = ctx.PublishMessage.Retain;
         }

         return ValueTask.CompletedTask;
      });

      await broker.StartAsync();

      var clientA = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientB = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientC = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await clientA.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("nr-a").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await clientB.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("nr-b").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var storeB = new SignalingTokenRevocationStore(clock);

         await using var syncA = new MqttTokenRevocationSync(
            clientA,
            options: new MqttPipelineOptions
            {
               NodeId = "nr-node-a",
               TopicPrefix = "beskar/noretain",
               RetainRevocations = false
            },
            timeProvider: clock);

         await using var syncB = new MqttTokenRevocationSync(
            clientB,
            innerStore: storeB,
            options: new MqttPipelineOptions
            {
               NodeId = "nr-node-b",
               TopicPrefix = "beskar/noretain",
               RetainRevocations = false
            },
            timeProvider: clock);

         await syncA.StartAsync();
         await syncB.StartAsync();

         await syncA.RevokeAndPublishAsync("tok-ephemeral-1", clock.GetUtcNow().AddHours(1));
         await storeB.WaitForRevokedAsync("tok-ephemeral-1", TimeSpan.FromSeconds(5));

         await Assert.That(observedRetain).IsFalse();
         await Assert.That(syncB.IsRevoked("tok-ephemeral-1")).IsTrue();

         await clientC.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("nr-c").WithProtocolVersion(MqttProtocolVersion.V50).Build());
         var storeC = new SignalingTokenRevocationStore(clock);

         await using var syncC = new MqttTokenRevocationSync(
            clientC,
            innerStore: storeC,
            options: new MqttPipelineOptions
            {
               NodeId = "nr-node-c",
               TopicPrefix = "beskar/noretain",
               RetainRevocations = false
            },
            timeProvider: clock);

         await syncC.StartAsync();
         await syncA.RevokeAndPublishAsync("tok-barrier", clock.GetUtcNow().AddHours(1));
         await storeC.WaitForRevokedAsync("tok-barrier", TimeSpan.FromSeconds(5));

         await Assert.That(syncC.IsRevoked("tok-barrier")).IsTrue();
         await Assert.That(syncC.IsRevoked("tok-ephemeral-1")).IsFalse();
      }
      finally
      {
         if (clientC.IsConnected)
         {
            await clientC.DisconnectAsync(new DisconnectOptions());
         }

         await clientB.DisconnectAsync(new DisconnectOptions());
         await clientA.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   private static PublishOptions BuildSignedEvent(
      byte[] topicUtf8,
      byte[] payload,
      byte[] keyBytes,
      string nodeId,
      long tsUnix,
      string nonce)
   {
      var options = new PublishOptions(256)
      {
         TopicUtf8Bytes = topicUtf8,
         Payload = new ReadOnlySequence<byte>(payload),
         QualityOfService = QualityOfServiceType.AtLeastOnce
      };

      options.UserProperties.Add(MqttPipelineHeaders.NodeUtf8, Encoding.UTF8.GetBytes(nodeId));
      options.UserProperties.Add(MqttPipelineHeaders.TimestampUtf8, Encoding.UTF8.GetBytes(tsUnix.ToString(CultureInfo.InvariantCulture)));
      options.UserProperties.Add(MqttPipelineHeaders.NonceUtf8, Encoding.ASCII.GetBytes(nonce));

      var sig = new byte[MqttPipelineSignature.SignatureUtf8Length];
      MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, payload, options.UserProperties, "x-beskar-signature"u8, keyBytes, sig);
      options.UserProperties.Add("x-beskar-signature"u8, sig);

      return options;
   }
}
