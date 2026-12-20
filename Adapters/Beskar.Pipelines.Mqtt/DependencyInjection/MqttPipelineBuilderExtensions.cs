using System.Text.Json.Serialization;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Mqtt.Bridge;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Revocation;
using Beskar.Pipelines.Mqtt.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beskar.Pipelines.Mqtt.DependencyInjection;

/// <summary>
/// Fluent <see cref="IPipelineBuilder"/> extensions for enabling MQTT v5.0 distributed event bridging and cluster-wide token revocation synchronization.
/// </summary>
public static class MqttPipelineBuilderExtensions
{
   extension(IPipelineBuilder builder)
   {
      /// <summary>Registers <see cref="MqttExternalEventBridge"/> (as <see cref="IExternalEventBridge"/>) and <see cref="MqttEventSubscriber"/> backed by a source-generated <see cref="JsonSerializerContext"/>.</summary>
      public IPipelineBuilder UseMqttEventBridge(
         IMqttClient client,
         JsonSerializerContext serializerContext,
         Action<MqttPipelineOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(serializerContext);
         return builder.UseMqttEventBridge(client, new JsonContextMqttEventSerializer(serializerContext), configure);
      }

      /// <summary>Registers <see cref="MqttExternalEventBridge"/> (as <see cref="IExternalEventBridge"/>) and <see cref="MqttEventSubscriber"/> using a custom <see cref="IMqttEventSerializer"/>.</summary>
      public IPipelineBuilder UseMqttEventBridge(
         IMqttClient client,
         IMqttEventSerializer serializer,
         Action<MqttPipelineOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(client);
         ArgumentNullException.ThrowIfNull(serializer);

         var options = CreateOptions(configure);
         RegisterEventBridge(builder.Services, client, serializer, options);
         return builder;
      }

      /// <summary>Registers <see cref="MqttTokenRevocationSync"/> and replaces <see cref="ITokenRevocationStore"/> so session revocations propagate across cluster nodes over retained MQTT v5.0 topics.</summary>
      public IPipelineBuilder UseMqttTokenRevocationSync(
         IMqttClient client,
         Action<MqttPipelineOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(client);

         var options = CreateOptions(configure);
         RegisterRevocationSync(builder.Services, client, options);
         return builder;
      }

      /// <summary>Enables both MQTT v5.0 distributed event bridging/subscriptions and retained cluster token revocation sync sharing one <see cref="MqttPipelineOptions"/> configuration.</summary>
      public IPipelineBuilder UseMqttCluster(
         IMqttClient client,
         JsonSerializerContext serializerContext,
         Action<MqttPipelineOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(serializerContext);
         return builder.UseMqttCluster(client, new JsonContextMqttEventSerializer(serializerContext), configure);
      }

      /// <summary>Enables both MQTT v5.0 distributed event bridging/subscriptions and retained cluster token revocation sync using a custom <see cref="IMqttEventSerializer"/>.</summary>
      public IPipelineBuilder UseMqttCluster(
         IMqttClient client,
         IMqttEventSerializer serializer,
         Action<MqttPipelineOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(client);
         ArgumentNullException.ThrowIfNull(serializer);

         var options = CreateOptions(configure);
         RegisterEventBridge(builder.Services, client, serializer, options);
         RegisterRevocationSync(builder.Services, client, options);
         return builder;
      }
   }

   private static MqttPipelineOptions CreateOptions(Action<MqttPipelineOptions>? configure)
   {
      var options = new MqttPipelineOptions();
      configure?.Invoke(options);
      return options;
   }

   private static void RegisterEventBridge(
      IServiceCollection services,
      IMqttClient client,
      IMqttEventSerializer serializer,
      MqttPipelineOptions options)
   {
      services.Replace(ServiceDescriptor.Singleton(serializer));
      services.Replace(ServiceDescriptor.Singleton(sp => new MqttExternalEventBridge(client, serializer, options, sp.GetService<TimeProvider>())));
      services.Replace(ServiceDescriptor.Singleton<IExternalEventBridge>(sp => sp.GetRequiredService<MqttExternalEventBridge>()));
      services.Replace(ServiceDescriptor.Singleton(sp => new MqttEventSubscriber(client, serializer, options, sp.GetService<TimeProvider>())));
   }

   private static void RegisterRevocationSync(
      IServiceCollection services,
      IMqttClient client,
      MqttPipelineOptions options)
   {
      services.Replace(ServiceDescriptor.Singleton(sp =>
      {
         var timeProvider = sp.GetRequiredService<TimeProvider>();
         var pipelineOptions = sp.GetService<PipelineOptions>();
         var innerStore = new InMemoryTokenRevocationStore(
            timeProvider,
            maxEntries: pipelineOptions?.MaxRevokedTokens ?? 100_000);

         return new MqttTokenRevocationSync(
            client,
            innerStore,
            options,
            timeProvider);
      }));

      services.Replace(ServiceDescriptor.Singleton<ITokenRevocationStore>(sp => sp.GetRequiredService<MqttTokenRevocationSync>()));
   }
}
