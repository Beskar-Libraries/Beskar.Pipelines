using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Caching;
using Beskar.Pipelines.Concurrency;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Dispatch;
using Beskar.Pipelines.Idempotency;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.Observability;
using Beskar.Pipelines.RateLimiting;
using Beskar.Pipelines.Stages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beskar.Pipelines.DependencyInjection;

/// <summary>
/// Dependency injection entry points for <c>Beskar.Pipelines</c>.
/// </summary>
public static class PipelineServiceCollectionExtensions
{
   extension(IServiceCollection services)
   {
      /// <summary>Registers <c>Beskar.Pipelines</c> core dispatch, pooling, metrics, localization, rate limiting, idempotency, revocation, and built-in stages.</summary>
      public IPipelineBuilder AddBeskarPipelines(Action<PipelineOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(services);

         PipelineOptions? existingOptions = null;

         for (var i = 0; i < services.Count; i++)
         {
            if (services[i].ServiceType == typeof(PipelineOptions)
               && services[i].ImplementationInstance is PipelineOptions registeredOptions)
            {
               existingOptions = registeredOptions;
               break;
            }
         }

         PipelineOptions options;

         if (existingOptions is not null)
         {
            options = existingOptions;
            configure?.Invoke(options);
         }
         else
         {
            options = new PipelineOptions();
            configure?.Invoke(options);
            services.TryAddSingleton(options);
         }

         services.TryAddSingleton(TimeProvider.System);
         services.TryAddSingleton(new LanguageOptions());
         services.TryAddSingleton(new HmacAuthOptions());

         if (options.EnableMetrics)
         {
            services.TryAddSingleton<PipelineMetrics>();
         }
         else
         {
            services.RemoveAll<PipelineMetrics>();
         }

         services.TryAddSingleton<IPipelineLocalizer>(static sp =>
         {
            var langOptions = sp.GetRequiredService<LanguageOptions>();
            return new DictionaryPipelineLocalizer(langOptions.DefaultLanguage);
         });

         services.TryAddSingleton<IRateLimiter>(static sp => new FixedWindowRateLimiter(
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<PipelineOptions>().MaxRateLimitKeys));

         services.TryAddSingleton<ITokenRevocationStore>(static sp => new InMemoryTokenRevocationStore(
            sp.GetRequiredService<TimeProvider>(),
            maxEntries: sp.GetRequiredService<PipelineOptions>().MaxRevokedTokens));

         services.TryAddSingleton<ITokenAuthenticator>(RejectAllTokenAuthenticator.Shared);

         services.TryAddSingleton<IIdempotencyStore>(static sp => new InMemoryIdempotencyStore(
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<PipelineOptions>().MaxIdempotencyEntries));

         services.TryAddSingleton<IConcurrencyLimiter, InMemoryConcurrencyLimiter>();

         services.TryAddSingleton<IResponseCache>(static sp => new InMemoryResponseCache(
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<PipelineOptions>().MaxResponseCacheEntries));

         services.TryAddSingleton(typeof(ExceptionHandlingStage<,>));
         services.TryAddSingleton(typeof(MetricsStage<,>));
         services.TryAddSingleton(typeof(CorrelationStage<,>));
         services.TryAddSingleton(typeof(LanguageResolutionStage<,>));
         services.TryAddSingleton(typeof(TimeoutStage<,>));
         services.TryAddSingleton(typeof(RetryStage<,>));
         services.TryAddSingleton(typeof(ValidationStage<,>));
         services.TryAddSingleton(typeof(AuthorizationStage<,>));
         services.TryAddSingleton(typeof(ConcurrencyLimitStage<,>));
         services.TryAddSingleton(typeof(RateLimitStage<,>));
         services.TryAddSingleton(typeof(ResponseCacheStage<,>));
         services.TryAddSingleton(typeof(IdempotencyStage<,>));

         services.TryAddSingleton<PipelineContextPool>(static sp => new PipelineContextPool(
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<PipelineOptions>().MaxPooledContexts));

         services.TryAddScoped<IPipelineDispatcher>(static sp => new PipelineDispatcher(
            sp,
            sp.GetRequiredService<PipelineContextPool>(),
            sp.GetService<IExternalEventBridge>()));

         return new PipelineBuilder(services);
      }
   }
}
