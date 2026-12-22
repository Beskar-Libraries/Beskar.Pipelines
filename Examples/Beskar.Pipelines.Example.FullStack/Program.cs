using System.Buffers;
using System.Globalization;
using System.Text;
using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Models;
using Beskar.Audit.DependencyInjection;
using Beskar.Audit.Integrity;
using Beskar.Audit.Sinks.DependencyInjection;
using Beskar.Audit.Sinks.Memory;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Memory.Extensions;
using Beskar.Pipelines;
using Beskar.Pipelines.Audit.DependencyInjection;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Example.FullStack;
using Beskar.Pipelines.Example.FullStack.Requests;
using Beskar.Pipelines.Example.FullStack.Serialization;
using Beskar.Pipelines.FeatureFlags.DependencyInjection;
using Beskar.Pipelines.Mqtt.Bridge;
using Beskar.Pipelines.Mqtt.DependencyInjection;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Revocation;
using Beskar.Pipelines.Mqtt.Server;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

Console.WriteLine("=== Beskar.Pipelines Full-Stack Cluster Example (Pipelines + FeatureFlags + Audit + MQTT v5.0) ===");
Console.WriteLine();

const string authKey = "beskar-cluster-session-signing-key-32b!";
const string mqttSecret = "beskar-cluster-mqtt-hmac-secret-32b!";
var endPoint = new MemoryEndPoint($"beskar-pipelines-fullstack-{Guid.NewGuid():N}");

var broker = MqttServerFactory.CreateBuilder()
   .UseMemory(endPoint)
   .WithDefaultClientIdGenerator()
   .Build();

var clientA = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
var clientB = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
var clientC = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
var rogueClient = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

var brokerStarted = false;
MqttPipelineServerGovernance? governance = null;

try
{
   await broker.StartAsync();
   brokerStarted = true;

   governance = new MqttPipelineServerGovernance(broker, mqttSecret);

   await clientA.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("node-a").WithProtocolVersion(MqttProtocolVersion.V50).Build());
   await clientB.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("node-b").WithProtocolVersion(MqttProtocolVersion.V50).Build());
   await rogueClient.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("rogue").WithProtocolVersion(MqttProtocolVersion.V50).Build());
   var revocationsStoreB = new SignalingRevocationStore(TimeProvider.System);
   await using var nodeA = BuildNode(clientA, "node-a");
   await using var nodeB = BuildNode(clientB, "node-b", revocationsStoreB);

   var flagStoreA = nodeA.GetRequiredService<IMutableFlagStore>();
   var auditSinkA = nodeA.GetRequiredService<InMemoryAuditSink>();
   var revocationsA = nodeA.GetRequiredService<MqttTokenRevocationSync>();
   var revocationsB = nodeB.GetRequiredService<MqttTokenRevocationSync>();
   var subscriberB = nodeB.GetRequiredService<MqttEventSubscriber>();

   await revocationsA.StartAsync();
   await revocationsB.StartAsync();

   var receivedOnNodeB = new TaskCompletionSource<(MqttEventEnvelope Envelope, ClusterOrderCreatedEvent Event)>(
      TaskCreationOptions.RunContinuationsAsynchronously);

   await using var orderSub = await subscriberB.SubscribeAsync<ClusterOrderCreatedEvent>(
      "orders/#",
      (env, evt, _) =>
      {
         receivedOnNodeB.TrySetResult((env, evt));
         return ValueTask.CompletedTask;
      });

   var authA = nodeA.GetRequiredService<ITokenAuthenticator>();
   var principal = new PipelinePrincipal(
      userId: "user-din",
      displayName: "Din Djarin",
      tenantId: "acme-eu",
      roles: ["member", "admin"],
      scopes: ["orders:write"],
      expiresAtUtc: DateTimeOffset.UtcNow.AddHours(2),
      tokenId: "tok-cluster-01");

   var token = authA.IssueToken(principal);

   Console.WriteLine("[1] FeatureGate blocks checkout.v2 before flag is enabled (localized German error):");

   await using (var scopeA = nodeA.CreateAsyncScope())
   {
      var dispatcherA = scopeA.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var transport = CreateAuthedTransport(token, "de-DE");
      var blocked = await dispatcherA.SendAsync(new CreateClusterOrderCommand("ORD-100", "BESKAR-01", 499.00m), transport);
      Console.WriteLine($"    Blocked ({blocked.Error.Kind} / {blocked.Error.Code}): {blocked.Error.Message}");
   }

   Console.WriteLine();
   Console.WriteLine("[2] Enabling checkout.v2 for tenant 'acme-eu' -> Node A executes, audits, and bridges signed MQTT v5.0 event to Node B:");

   await flagStoreA.SetAsync(
      new FlagDefinition
      {
         Key = "checkout.v2",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         FallthroughValue = FlagValue.False,
         OffValue = FlagValue.False,
         KillSwitchValue = FlagValue.False,
         Rules =
         [
            new FlagRule
            {
               Id = "rule-acme",
               Conditions = [FlagCondition.Equal("tenantId", "acme-eu")],
               ServeValue = FlagValue.True
            }
         ]
      },
      FlagMutationContext.By("ops"));

   await using (var scopeA = nodeA.CreateAsyncScope())
   {
      var dispatcherA = scopeA.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var transport = CreateAuthedTransport(token, "en");
      var created = await dispatcherA.SendAsync(new CreateClusterOrderCommand("ORD-101", "BESKAR-01", 499.00m), transport);
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"    Node A created : {created.Value!.OrderRef} ({created.Value.Sku}, {created.Value.Amount:F2})"));
   }

   var (envB, evtB) = await receivedOnNodeB.Task.WaitAsync(TimeSpan.FromSeconds(5));
   Console.WriteLine($"    Node B received: topic='{envB.Topic}', from='{envB.OriginNodeId}', tenant='{envB.TenantId}', user='{envB.UserId}', ref='{evtB.OrderRef}'");

   Console.WriteLine();
   Console.WriteLine("[3] Engaging emergency kill switch on checkout.v2 -> immediate 503 block:");
   await flagStoreA.SetKillSwitchAsync(
      "checkout.v2",
      active: true,
      mutation: FlagMutationContext.By("sre", "Downstream payment outage"));

   await using (var scopeA = nodeA.CreateAsyncScope())
   {
      var dispatcherA = scopeA.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var transport = CreateAuthedTransport(token, "en");
      var killed = await dispatcherA.SendAsync(new CreateClusterOrderCommand("ORD-102", "BESKAR-02", 199.00m), transport);
      Console.WriteLine($"    Kill-switch result: {killed.Error.Kind} ({transport.ResponseMetadata.GetValueOrDefault("X-Feature-Gate-Reason")}) - {killed.Error.Message}");
   }

   Console.WriteLine();
   Console.WriteLine("[4] Rogue client attempts unsigned publish -> blocked by MqttPipelineServerGovernance:");
   var forgedAck = await rogueClient.PublishAsync(new PublishOptions(64)
   {
      TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/pipelines/events/orders/created"),
      Payload = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes("""{"orderRef":"FORGED","sku":"X","amount":1}""")),
      QualityOfService = QualityOfServiceType.AtLeastOnce
   });

   Console.WriteLine($"    Forged ACK={forgedAck.Success.ReasonCode}, Governance Allowed={governance.TotalAllowed}, Blocked={governance.TotalBlocked}");

   Console.WriteLine();
   Console.WriteLine("[5] Node A revokes compromised token -> Node B rejects immediately & late-joining Node C auto-hydrates retained revocation:");
   await revocationsA.RevokeAndPublishAsync(principal.TokenId, principal.ExpiresAtUtc);
   await revocationsStoreB.WaitForRevokedAsync(principal.TokenId, TimeSpan.FromSeconds(5));

   await using (var scopeB = nodeB.CreateAsyncScope())
   {
      var dispatcherB = scopeB.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var rejectedOnB = await dispatcherB.SendAsync(new GetClusterProfileQuery(), CreateAuthedTransport(token, "en"));
      Console.WriteLine($"    Node B post-revocation : {rejectedOnB.Error.Kind} ({rejectedOnB.Error.Code})");
   }

   var revocationsStoreC = new SignalingRevocationStore(TimeProvider.System);
   await clientC.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("node-c-late").WithProtocolVersion(MqttProtocolVersion.V50).Build());
   await using var nodeC = BuildNode(clientC, "node-c", revocationsStoreC);
   var revocationsC = nodeC.GetRequiredService<MqttTokenRevocationSync>();
   await revocationsC.StartAsync();
   await revocationsStoreC.WaitForRevokedAsync(principal.TokenId, TimeSpan.FromSeconds(5));

   Console.WriteLine($"    Node C auto-hydrated   : IsRevoked('{principal.TokenId}') = {revocationsC.IsRevoked(principal.TokenId)}");

   Console.WriteLine();
   Console.WriteLine("[6] Verifying Beskar.Audit SHA-256 tamper-evident hash chain:");
   var auditRecords = auditSinkA.Snapshot();

   for (var i = 0; i < auditRecords.Count; i++)
   {
      var r = auditRecords[i];
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"    #{r.ScopeSequence.Value} [{r.Severity}] {r.EventCode} | scope={r.ScopeType}:{r.ScopeId} | actor={r.ActorId} | target={r.TargetId} | {r.Message}"));
   }

   var tenantChain = auditRecords
      .Where(static r => r.ScopeType == "tenant" && r.ScopeId == "acme-eu")
      .OrderBy(static r => r.ScopeSequence.Value)
      .ToList();

   var chainResult = await AuditChainVerifier.VerifyAsync(ToAsyncEnumerable(tenantChain));
   Console.WriteLine(string.Create(
      CultureInfo.InvariantCulture,
      $"    Hash Chain Valid: {chainResult.IsValid} ({chainResult.VerifiedCount} records verified)"));
}
finally
{
   if (clientC.IsConnected)
   {
      await clientC.DisconnectAsync(new DisconnectOptions());
   }

   if (rogueClient.IsConnected)
   {
      await rogueClient.DisconnectAsync(new DisconnectOptions());
   }

   if (clientB.IsConnected)
   {
      await clientB.DisconnectAsync(new DisconnectOptions());
   }

   if (clientA.IsConnected)
   {
      await clientA.DisconnectAsync(new DisconnectOptions());
   }

   governance?.Dispose();

   if (brokerStarted)
   {
      await broker.StopAsync();
   }
}

static ServiceProvider BuildNode(IMqttClient mqttClient, string nodeId, ITokenRevocationStore? customRevocationStore = null)
{
   var services = new ServiceCollection();

   services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder)
      .AddInMemorySink();

   services.AddBeskarFeatureFlags();

   services
      .AddBeskarPipelines()
      .UseHmacAuthentication(auth => auth.SecretKey = authKey)
      .UseLocalization(lang => lang.SupportedLanguages = ["en", "de", "es"])
      .UseFeatureFlags(ff =>
      {
         ff.Environment = "prod";
         ff.WriteBlockedReasonHeader = true;
      })
      .UseBeskarAudit(audit =>
      {
         audit.MessageFormatter = e => string.Create(
            CultureInfo.InvariantCulture,
            $"[{e.Category}] {e.ActorId} -> {e.EventCode} ({e.TargetId}) = {e.Outcome}");
      })
      .UseMqttCluster(mqttClient, ClusterEventJsonContext.Default, mqtt =>
      {
         mqtt.NodeId = nodeId;
         mqtt.HmacSecret = mqttSecret;
      })
      .AddGeneratedPipelineHandlers();

   if (customRevocationStore is not null)
   {
      var mqttOpts = new MqttPipelineOptions
      {
         NodeId = nodeId,
         HmacSecret = mqttSecret
      };

      services.Replace(ServiceDescriptor.Singleton(sp =>
         new MqttTokenRevocationSync(mqttClient, customRevocationStore, mqttOpts, sp.GetRequiredService<TimeProvider>())));
      services.Replace(ServiceDescriptor.Singleton<ITokenRevocationStore>(sp =>
         sp.GetRequiredService<MqttTokenRevocationSync>()));
   }

   return services.BuildServiceProvider(new ServiceProviderOptions
   {
      ValidateOnBuild = true,
      ValidateScopes = true
   });
}

static InMemoryTransportContext CreateAuthedTransport(string token, string language)
   => new InMemoryTransportContext()
      .WithMetadata("Authorization", $"Bearer {token}")
      .WithMetadata("Accept-Language", language);

static async IAsyncEnumerable<AuditRecord> ToAsyncEnumerable(List<AuditRecord> list)
{
   for (var i = 0; i < list.Count; i++)
   {
      yield return list[i];
   }

   await Task.CompletedTask;
}
