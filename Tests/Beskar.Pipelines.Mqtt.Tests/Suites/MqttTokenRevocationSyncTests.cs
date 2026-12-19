using System.Buffers;
using System.Text;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Memory.Extensions;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Revocation;
using Beskar.Pipelines.Mqtt.Tests.Fixtures;

namespace Beskar.Pipelines.Mqtt.Tests.Suites;

public sealed class MqttTokenRevocationSyncTests
{
   [Test]
   public async Task RevocationsPropagateLiveHydrateLateJoinersHandleSpecialCharsAndSkipExpired()
   {
      const string secret = "revocation-sync-hmac-secret-32b!";
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-mqtt-rev-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var clientA = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientB = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientC = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var spoofer = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await clientA.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rev-a").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await clientB.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rev-b").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await spoofer.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rev-spoof").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         await using var syncA = new MqttTokenRevocationSync(clientA, options: new MqttPipelineOptions { NodeId = "node-a", HmacSecret = secret }, timeProvider: clock);
         await using var syncB = new MqttTokenRevocationSync(clientB, options: new MqttPipelineOptions { NodeId = "node-b", HmacSecret = secret }, timeProvider: clock);

         await syncA.StartAsync();
         await syncB.StartAsync();

         var exp1 = clock.GetUtcNow().AddMinutes(10);
         var exp2 = clock.GetUtcNow().AddHours(2);
         const string specialTokenId = "tenant/a+b#1";

         syncA.Revoke("tok-bg-1", exp1);
         await syncA.FlushAsync();
         await syncA.RevokeAndPublishAsync(specialTokenId, exp2);

         await Assert.That(syncA.IsRevoked("tok-bg-1")).IsTrue();
         await Assert.That(syncA.IsRevoked(specialTokenId)).IsTrue();
         await Assert.That(syncA.TotalPublished).IsEqualTo(2);

         using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
         {
            while ((!syncB.IsRevoked("tok-bg-1") || !syncB.IsRevoked(specialTokenId)) && !cts.IsCancellationRequested)
            {
               await Task.Delay(5, cts.Token);
            }
         }

         await Assert.That(syncB.IsRevoked("tok-bg-1")).IsTrue();
         await Assert.That(syncB.IsRevoked(specialTokenId)).IsTrue();
         await Assert.That(syncB.TotalApplied).IsEqualTo(2);

         clock.Advance(TimeSpan.FromMinutes(30));

         await clientC.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rev-c").WithProtocolVersion(MqttProtocolVersion.V50).Build());
         await using var syncC = new MqttTokenRevocationSync(clientC, options: new MqttPipelineOptions { NodeId = "node-c", HmacSecret = secret }, timeProvider: clock);
         await syncC.StartAsync();

         using (var hydrateCts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
         {
            while (!syncC.IsRevoked(specialTokenId) && !hydrateCts.IsCancellationRequested)
            {
               await Task.Delay(5, hydrateCts.Token);
            }
         }

         await Assert.That(syncC.IsRevoked(specialTokenId)).IsTrue();
         await Assert.That(syncC.IsRevoked("tok-bg-1")).IsFalse();

         var spoofReject = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
         await using var unsignedSync = new MqttTokenRevocationSync(
            spoofer,
            options: new MqttPipelineOptions
            {
               NodeId = "verify-spoof",
               TopicPrefix = "beskar/spoof",
               OnRejectedMessage = (_, detail) => spoofReject.TrySetResult(detail)
            },
            timeProvider: clock);

         await unsignedSync.StartAsync();

         var mismatchedPayload = Encoding.UTF8.GetBytes($"{{\"tid\":\"real-victim\",\"exp\":{clock.GetUtcNow().AddHours(1).ToUnixTimeSeconds()}}}");

         await clientA.PublishAsync(new PublishOptions(64)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/spoof/revocations/different-topic-id"),
            Payload = new ReadOnlySequence<byte>(mismatchedPayload),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         });

         var detail = await spoofReject.Task.WaitAsync(TimeSpan.FromSeconds(5));

         await Assert.That(unsignedSync.IsRevoked("real-victim")).IsFalse();
         await Assert.That(unsignedSync.TotalRejected).IsEqualTo(1);
         await Assert.That(detail.Contains("does not match", StringComparison.OrdinalIgnoreCase)).IsTrue();
      }
      finally
      {
         if (clientC.IsConnected)
         {
            await clientC.DisconnectAsync(new DisconnectOptions());
         }

         await spoofer.DisconnectAsync(new DisconnectOptions());
         await clientB.DisconnectAsync(new DisconnectOptions());
         await clientA.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task RevocationSyncClampsFarFutureExpiryAndSetsMessageExpiryInterval()
   {
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-mqtt-exp-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      uint? observedExpiry = null;
      using var interceptor = broker.Events.OnPublishIntercept.Add((ctx, _) =>
      {
         if (ctx.PublishMessage.Topic.StartsWith("beskar/exp/revocations/", StringComparison.Ordinal))
         {
            observedExpiry = ctx.PublishMessage.MessageExpiryInterval;
         }

         return ValueTask.CompletedTask;
      });

      await broker.StartAsync();

      var clientA = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientB = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await clientA.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("exp-a").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await clientB.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("exp-b").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var optionsA = new MqttPipelineOptions
         {
            NodeId = "node-exp-a",
            TopicPrefix = "beskar/exp",
            MaxRevocationLifetime = TimeSpan.FromMinutes(2)
         };

         var optionsB = new MqttPipelineOptions
         {
            NodeId = "node-exp-b",
            TopicPrefix = "beskar/exp",
            MaxRevocationLifetime = TimeSpan.FromMinutes(2)
         };

         await using var syncA = new MqttTokenRevocationSync(clientA, options: optionsA, timeProvider: clock);
         await using var syncB = new MqttTokenRevocationSync(clientB, options: optionsB, timeProvider: clock);

         await syncA.StartAsync();
         await syncB.StartAsync();

         await syncA.RevokeAndPublishAsync("tok-far-future", clock.GetUtcNow().AddDays(365));

         await Assert.That(observedExpiry).IsNotNull();
         await Assert.That(observedExpiry!.Value).IsEqualTo(120u);

         var farPayload = Encoding.UTF8.GetBytes($"{{\"tid\":\"tok-remote-9999\",\"exp\":{DateTimeOffset.MaxValue.ToUnixTimeSeconds()}}}");

         await clientA.PublishAsync(new PublishOptions(64)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/exp/revocations/tok-remote-9999"),
            Payload = new ReadOnlySequence<byte>(farPayload),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         });

         using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
         {
            while (!syncB.IsRevoked("tok-remote-9999") && !cts.IsCancellationRequested)
            {
               await Task.Delay(5, cts.Token);
            }
         }

         await Assert.That(syncB.IsRevoked("tok-remote-9999")).IsTrue();

         clock.Advance(TimeSpan.FromMinutes(3));

         await Assert.That(syncB.IsRevoked("tok-remote-9999")).IsFalse();
      }
      finally
      {
         await clientB.DisconnectAsync(new DisconnectOptions());
         await clientA.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }
}
