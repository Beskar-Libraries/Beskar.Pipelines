using System.Globalization;
using BenchmarkDotNet.Attributes;
using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.DependencyInjection;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Memory.Extensions;
using Beskar.Pipelines.Audit.DependencyInjection;
using Beskar.Pipelines.Benchmarks.Requests;
using Beskar.Pipelines.Benchmarks.Support;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.FeatureFlags.DependencyInjection;
using Beskar.Pipelines.Mqtt.Bridge;
using Beskar.Pipelines.Mqtt.DependencyInjection;
using Beskar.Pipelines.Mqtt.Revocation;
using Beskar.Pipelines.Mqtt.Server;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Benchmarks.Suites;

[MemoryDiagnoser]
[ShortRunJob]
public class PipelineAdapterBenchmarks
{
   private const string MqttSecret = "bench-mqtt-hmac-secret-32-bytes!";

   private MqttServer _broker = null!;
   private MqttPipelineServerGovernance _governance = null!;
   private IMqttClient _clientA = null!;
   private IMqttClient _clientB = null!;
   private IAsyncDisposable _subHandle = null!;

   private ServiceProvider _providerA = null!;
   private ServiceProvider _providerB = null!;
   private IServiceScope _scopeA = null!;
   private IPipelineDispatcher _dispatcherA = null!;
   private MqttTokenRevocationSync _revocationsA = null!;
   private InMemoryTransportContext _transport = null!;
   private PipelineContext _mqttEventContext = null!;
   private BenchDistributedOrderEvent _distributedEvent = null!;

   private TaskCompletionSource? _pendingReceive;

   [GlobalSetup]
   public void Setup()
   {
      var endPoint = new MemoryEndPoint($"beskar-pipe-bench-{Guid.NewGuid():N}");

      _broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      _broker.StartAsync().GetAwaiter().GetResult();
      _governance = new MqttPipelineServerGovernance(_broker, MqttSecret);

      _clientA = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      _clientB = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      _clientA.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("bench-a").WithProtocolVersion(MqttProtocolVersion.V50).Build())
         .GetAwaiter().GetResult();
      _clientB.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("bench-b").WithProtocolVersion(MqttProtocolVersion.V50).Build())
         .GetAwaiter().GetResult();

      _providerA = BuildNode(_clientA, "bench-a");
      _providerB = BuildNode(_clientB, "bench-b");

      var flagStoreA = _providerA.GetRequiredService<IMutableFlagStore>();
      flagStoreA.SetAsync(FlagDefinition.CreateBoolean("bench.enabled", enabled: true)).GetAwaiter().GetResult();
      flagStoreA.SetAsync(FlagDefinition.CreateBoolean("bench.killed", enabled: true).WithKillSwitch(true)).GetAwaiter().GetResult();

      _revocationsA = _providerA.GetRequiredService<MqttTokenRevocationSync>();
      _revocationsA.StartAsync().GetAwaiter().GetResult();

      var revocationExpiry = DateTimeOffset.UtcNow.AddHours(1);

      for (var i = 0; i < 100; i++)
      {
         _revocationsA.Revoke(string.Create(CultureInfo.InvariantCulture, $"tok-revoked-{i}"), revocationExpiry);
      }

      _revocationsA.FlushAsync().AsTask().GetAwaiter().GetResult();

      var subB = _providerB.GetRequiredService<MqttEventSubscriber>();
      _subHandle = subB.SubscribeAsync<BenchDistributedOrderEvent>(
         "bench/#",
         (_, _, _) =>
         {
            Volatile.Read(ref _pendingReceive)?.TrySetResult();
            return ValueTask.CompletedTask;
         }).GetAwaiter().GetResult();

      _scopeA = _providerA.CreateScope();
      _dispatcherA = _scopeA.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      _transport = new InMemoryTransportContext(correlationId: "corr-adapt-1")
         .WithMetadata("Accept-Language", "en");

      _mqttEventContext = _dispatcherA.RentContext(_transport);
      _distributedEvent = new BenchDistributedOrderEvent(42, 199.95m);
   }

   [GlobalCleanup]
   public void Cleanup()
   {
      if (_dispatcherA is not null && _mqttEventContext is not null)
      {
         _dispatcherA.ReturnContext(_mqttEventContext);
      }

      _scopeA?.Dispose();

      if (_subHandle is not null)
      {
         _subHandle.DisposeAsync().GetAwaiter().GetResult();
      }

      _providerB?.Dispose();
      _providerA?.Dispose();

      if (_clientB is { IsConnected: true })
      {
         _clientB.DisconnectAsync(new DisconnectOptions()).GetAwaiter().GetResult();
      }

      if (_clientA is { IsConnected: true })
      {
         _clientA.DisconnectAsync(new DisconnectOptions()).GetAwaiter().GetResult();
      }

      _governance?.Dispose();

      if (_broker is not null)
      {
         _broker.StopAsync().GetAwaiter().GetResult();
      }
   }

   [Benchmark]
   public int FeatureGateEnabledPassThrough()
      => _dispatcherA.SendAsync(new BenchFeatureGatedQuery(41), _transport).GetAwaiter().GetResult().Value;

   [Benchmark]
   public bool FeatureGateKillSwitchBlock()
      => _dispatcherA.SendAsync(new BenchFeatureKilledQuery(41), _transport).GetAwaiter().GetResult().IsFailure;

   [Benchmark]
   public int AuditedCommandSha256HashChain()
      => _dispatcherA.SendAsync(new BenchAuditedCommand(41), _transport).GetAwaiter().GetResult().Value;

   [Benchmark]
   public bool MqttTokenRevocationLocalLookupMiss()
      => _revocationsA.IsRevoked("tok-active-session");

   [Benchmark]
   public bool MqttTokenRevocationLocalLookupHit()
      => _revocationsA.IsRevoked("tok-revoked-50");

   [Benchmark]
   public void MqttSignedDistributedEventEndToEnd()
   {
      var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      Volatile.Write(ref _pendingReceive, tcs);

      _dispatcherA.PublishAsync(_distributedEvent, _mqttEventContext).GetAwaiter().GetResult();
      tcs.Task.GetAwaiter().GetResult();
   }

   private static ServiceProvider BuildNode(IMqttClient client, string nodeId)
   {
      var services = new ServiceCollection();

      services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder);
      services.AddSingleton<IAuditSink, NoOpAuditSink>();
      services.AddBeskarFeatureFlags();

      services
         .AddBeskarPipelines()
         .UseFeatureFlags()
         .UseBeskarAudit()
         .UseMqttCluster(client, BenchEventJsonContext.Default, mqtt =>
         {
            mqtt.NodeId = nodeId;
            mqtt.HmacSecret = MqttSecret;
         })
         .AddGeneratedPipelineHandlers();

      return services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });
   }
}
