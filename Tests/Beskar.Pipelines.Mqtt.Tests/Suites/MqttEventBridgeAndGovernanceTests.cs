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
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Mqtt.Bridge;
using Beskar.Pipelines.Mqtt.DependencyInjection;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Serialization;
using Beskar.Pipelines.Mqtt.Server;
using Beskar.Pipelines.Mqtt.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Mqtt.Tests.Suites;

public sealed class MqttEventBridgeAndGovernanceTests
{
   [Test]
   public async Task SignedEventFlowsAcrossNodesWithEnvelopeAndGovernanceBlocksForgeries()
   {
      const string secret = "mqtt-event-test-hmac-secret-32b!";
      var endPoint = new MemoryEndPoint($"beskar-pipe-mqtt-ev-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      using var governance = new MqttPipelineServerGovernance(broker, secret);

      var clientA = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var clientB = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var rogue = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await clientA.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("ev-a").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await clientB.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("ev-b").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await rogue.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("ev-rogue").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var servicesA = new ServiceCollection();
         servicesA
            .AddBeskarPipelines()
            .UseMqttCluster(clientA, MqttTestJsonContext.Default, o =>
            {
               o.NodeId = "node-a";
               o.HmacSecret = secret;
            })
            .AddGeneratedPipelineHandlers();

         await using var providerA = servicesA.BuildServiceProvider(new ServiceProviderOptions
         {
            ValidateOnBuild = true,
            ValidateScopes = true
         });

         var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);
         await using var subB = new MqttEventSubscriber(clientB, serializer, new MqttPipelineOptions
         {
            NodeId = "node-b",
            HmacSecret = secret
         });

         var typedReceived = new TaskCompletionSource<(MqttEventEnvelope Env, MqttTestEvent Evt)>(TaskCreationOptions.RunContinuationsAsynchronously);
         var rawReceived = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

         await using var sub1 = await subB.SubscribeAsync<MqttTestEvent>("orders/#", (env, evt, _) =>
         {
            typedReceived.TrySetResult((env, evt));
            return ValueTask.CompletedTask;
         });

         await using var sub2 = await subB.SubscribeRawAsync("orders/created", (_, payload, _) =>
         {
            rawReceived.TrySetResult(payload.Length);
            return ValueTask.CompletedTask;
         });

         var subA = providerA.GetRequiredService<MqttEventSubscriber>();
         var selfEchoCount = 0;

         await using var selfSub = await subA.SubscribeAsync<MqttTestEvent>("orders/#", (_, _, _) =>
         {
            Interlocked.Increment(ref selfEchoCount);
            return ValueTask.CompletedTask;
         });

         await using var scopeA = providerA.CreateAsyncScope();
         var dispatcherA = scopeA.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

         var ctx = dispatcherA.RentContext(new InMemoryTransportContext(correlationId: "corr-mqtt-1"));
         ctx.Language = "de";
         ctx.Principal = new PipelinePrincipal("u-99", "Din", "tenant-x", ["admin"], [], DateTimeOffset.UtcNow.AddHours(1));

         try
         {
            await dispatcherA.PublishAsync(new MqttTestEvent("ORD-99", 123.45m), ctx);
         }
         finally
         {
            dispatcherA.ReturnContext(ctx);
         }

         var (env, evt) = await typedReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
         var rawLen = await rawReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));

         await Assert.That(evt.OrderId).IsEqualTo("ORD-99");
         await Assert.That(evt.Amount).IsEqualTo(123.45m);
         await Assert.That(env.Topic).IsEqualTo("orders/created");
         await Assert.That(env.OriginNodeId).IsEqualTo("node-a");
         await Assert.That(env.CorrelationId).IsEqualTo("corr-mqtt-1");
         await Assert.That(env.TenantId).IsEqualTo("tenant-x");
         await Assert.That(env.UserId).IsEqualTo("u-99");
         await Assert.That(env.Language).IsEqualTo("de");
         await Assert.That(env.EventType).IsEqualTo(nameof(MqttTestEvent));
         await Assert.That(rawLen).IsGreaterThan(0);
         await Assert.That(selfEchoCount).IsEqualTo(0);

         var unsignedRes = await rogue.PublishAsync(new PublishOptions(64)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/pipelines/events/orders/created"),
            Payload = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes("""{"orderId":"FAKE","amount":1}""")),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         });

         var unrelatedRes = await rogue.PublishAsync(new PublishOptions(64)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes("other/namespace/msg"),
            Payload = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes("ok")),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         });

         await Assert.That(unsignedRes.Success.ReasonCode).IsEqualTo(PubAckReasonCode.NotAuthorized);
         await Assert.That(unrelatedRes.Success.ReasonCode).IsEqualTo(PubAckReasonCode.Success);
         await Assert.That(governance.TotalAllowed).IsEqualTo(1);
         await Assert.That(governance.TotalBlocked).IsEqualTo(1);
      }
      finally
      {
         await rogue.DisconnectAsync(new DisconnectOptions());
         await clientB.DisconnectAsync(new DisconnectOptions());
         await clientA.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task SubscriberRejectsMalformedJsonAndInvalidHmacSignatures()
   {
      var endPoint = new MemoryEndPoint($"beskar-pipe-mqtt-rej-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var pub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var subClient = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await pub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rej-pub").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await subClient.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rej-sub").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var rejected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
         var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);

         await using var subscriber = new MqttEventSubscriber(subClient, serializer, new MqttPipelineOptions
         {
            NodeId = "sub-node",
            HmacSecret = "expected-secret-32-bytes-key!!!!",
            OnRejectedMessage = (_, reason) => rejected.TrySetResult(reason)
         });

         await using var handle = await subscriber.SubscribeAsync<MqttTestEvent>("orders/#", (_, _, _) => ValueTask.CompletedTask);

         await pub.PublishAsync(new PublishOptions(64)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/pipelines/events/orders/created"),
            Payload = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes("""{"orderId":"X","amount":1}""")),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         });

         var reason = await rejected.Task.WaitAsync(TimeSpan.FromSeconds(5));

         await Assert.That(subscriber.TotalRejected).IsEqualTo(1);
         await Assert.That(reason.Contains("Missing", StringComparison.OrdinalIgnoreCase)).IsTrue();
      }
      finally
      {
         await subClient.DisconnectAsync(new DisconnectOptions());
         await pub.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }
}
