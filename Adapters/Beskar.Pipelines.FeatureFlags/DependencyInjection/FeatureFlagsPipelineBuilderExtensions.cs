using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.FeatureFlags.Options;
using Beskar.Pipelines.FeatureFlags.Stages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beskar.Pipelines.FeatureFlags.DependencyInjection;

/// <summary>
/// Fluent <see cref="IPipelineBuilder"/> extensions enabling compile-time conditional <c>Beskar.FeatureFlags</c> gating via <c>[FeatureGate]</c>.
/// </summary>
public static class FeatureFlagsPipelineBuilderExtensions
{
   extension(IPipelineBuilder builder)
   {
      /// <summary>Registers <see cref="FeatureGateStage{TRequest, TResponse}"/> resolving <see cref="IFlagEvaluator"/> from DI.</summary>
      public IPipelineBuilder UseFeatureFlags(Action<PipelineFeatureFlagOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(builder);

         var options = new PipelineFeatureFlagOptions();
         configure?.Invoke(options);

         builder.Services.Replace(ServiceDescriptor.Singleton(options));
         builder.Services.TryAddSingleton(typeof(FeatureGateStage<,>));

         return builder;
      }

      /// <summary>Registers <see cref="FeatureGateStage{TRequest, TResponse}"/> backed by an explicit <see cref="IFlagEvaluator"/> singleton instance.</summary>
      public IPipelineBuilder UseFeatureFlags(
         IFlagEvaluator evaluator,
         Action<PipelineFeatureFlagOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(evaluator);

         var options = new PipelineFeatureFlagOptions();
         configure?.Invoke(options);

         builder.Services.Replace(ServiceDescriptor.Singleton(evaluator));
         builder.Services.Replace(ServiceDescriptor.Singleton(options));
         builder.Services.TryAddSingleton(typeof(FeatureGateStage<,>));

         return builder;
      }
   }
}
