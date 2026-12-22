using System.Diagnostics.CodeAnalysis;
using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Localization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beskar.Pipelines.DependencyInjection;

/// <summary>
/// Fluent configuration extensions for <see cref="IPipelineBuilder"/>.
/// </summary>
public static class PipelineBuilderExtensions
{
   extension(IPipelineBuilder builder)
   {
      /// <summary>Configures constant-time HMAC-SHA256 session and bearer authentication with key rotation and revocation support.</summary>
      public IPipelineBuilder UseHmacAuthentication(Action<HmacAuthOptions> configure)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(configure);

         var options = new HmacAuthOptions();
         configure(options);

         var keyMaterial = HmacKeyMaterial.ExtractAndValidate(options);
         var sanitizedOptions = options.CloneWithoutSecrets();
         options.ClearSecretReferences();

         builder.Services.Replace(ServiceDescriptor.Singleton(sanitizedOptions));
         builder.Services.Replace(ServiceDescriptor.Singleton<ITokenAuthenticator>(sp =>
            new HmacSessionAuthenticator(
               sanitizedOptions,
               keyMaterial,
               cloneKeyMaterial: true,
               sp.GetRequiredService<TimeProvider>(),
               sp.GetService<ITokenRevocationStore>())));

         return builder;
      }

      /// <summary>Replaces <see cref="ITokenAuthenticator"/> with a DI-resolved custom implementation.</summary>
      public IPipelineBuilder UseAuthenticator<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TAuthenticator>()
         where TAuthenticator : class, ITokenAuthenticator
         => ReplaceSingleton<ITokenAuthenticator, TAuthenticator>(builder);

      /// <summary>Configures supported languages, cookie and header negotiation, and optional custom translations.</summary>
      public IPipelineBuilder UseLocalization(
         Action<LanguageOptions> configure,
         IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? customTranslations = null)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(configure);

         var options = new LanguageOptions();
         configure(options);

         builder.Services.Replace(ServiceDescriptor.Singleton(options));
         builder.Services.Replace(ServiceDescriptor.Singleton<IPipelineLocalizer>(
            new DictionaryPipelineLocalizer(options.DefaultLanguage, customTranslations)));

         return builder;
      }

      /// <summary>Replaces <see cref="IPipelineLocalizer"/> with a DI-resolved custom implementation.</summary>
      public IPipelineBuilder UseLocalizer<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TLocalizer>()
         where TLocalizer : class, IPipelineLocalizer
         => ReplaceSingleton<IPipelineLocalizer, TLocalizer>(builder);

      /// <summary>Replaces <see cref="IRateLimiter"/> with a specific instance.</summary>
      public IPipelineBuilder UseRateLimiter(IRateLimiter rateLimiter)
         => ReplaceSingleton(builder, rateLimiter);

      /// <summary>Replaces <see cref="IRateLimiter"/> with a DI-resolved custom implementation.</summary>
      public IPipelineBuilder UseRateLimiter<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TRateLimiter>()
         where TRateLimiter : class, IRateLimiter
         => ReplaceSingleton<IRateLimiter, TRateLimiter>(builder);

      /// <summary>Replaces <see cref="ITokenRevocationStore"/> with a specific instance.</summary>
      public IPipelineBuilder UseTokenRevocationStore(ITokenRevocationStore store)
         => ReplaceSingleton(builder, store);

      /// <summary>Replaces <see cref="ITokenRevocationStore"/> with a DI-resolved custom implementation.</summary>
      public IPipelineBuilder UseTokenRevocationStore<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TStore>()
         where TStore : class, ITokenRevocationStore
         => ReplaceSingleton<ITokenRevocationStore, TStore>(builder);

      /// <summary>Replaces <see cref="IIdempotencyStore"/> with a specific instance.</summary>
      public IPipelineBuilder UseIdempotencyStore(IIdempotencyStore store)
         => ReplaceSingleton(builder, store);

      /// <summary>Replaces <see cref="IIdempotencyStore"/> with a DI-resolved custom implementation.</summary>
      public IPipelineBuilder UseIdempotencyStore<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TStore>()
         where TStore : class, IIdempotencyStore
         => ReplaceSingleton<IIdempotencyStore, TStore>(builder);

      /// <summary>Replaces <see cref="IConcurrencyLimiter"/> with a specific instance.</summary>
      public IPipelineBuilder UseConcurrencyLimiter(IConcurrencyLimiter limiter)
         => ReplaceSingleton(builder, limiter);

      /// <summary>Replaces <see cref="IConcurrencyLimiter"/> with a DI-resolved custom implementation.</summary>
      public IPipelineBuilder UseConcurrencyLimiter<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TLimiter>()
         where TLimiter : class, IConcurrencyLimiter
         => ReplaceSingleton<IConcurrencyLimiter, TLimiter>(builder);

      /// <summary>Replaces <see cref="IResponseCache"/> with a specific instance.</summary>
      public IPipelineBuilder UseResponseCache(IResponseCache cache)
         => ReplaceSingleton(builder, cache);

      /// <summary>Replaces <see cref="IResponseCache"/> with a DI-resolved custom implementation.</summary>
      public IPipelineBuilder UseResponseCache<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCache>()
         where TCache : class, IResponseCache
         => ReplaceSingleton<IResponseCache, TCache>(builder);

      /// <summary>Registers an <see cref="IPipelineExceptionObserver"/> instance notified when unhandled exceptions are shielded.</summary>
      public IPipelineBuilder UseExceptionObserver(IPipelineExceptionObserver observer)
         => ReplaceSingleton(builder, observer);

      /// <summary>Registers a DI-resolved <see cref="IPipelineExceptionObserver"/> notified when unhandled exceptions are shielded.</summary>
      public IPipelineBuilder UseExceptionObserver<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TObserver>()
         where TObserver : class, IPipelineExceptionObserver
         => ReplaceSingleton<IPipelineExceptionObserver, TObserver>(builder);

      /// <summary>Registers an <see cref="IExternalEventBridge"/> instance for forwarding <c>[DistributedEvent]</c> messages.</summary>
      public IPipelineBuilder UseExternalEventBridge(IExternalEventBridge bridge)
         => ReplaceSingleton(builder, bridge);

      /// <summary>Registers a DI-resolved <see cref="IExternalEventBridge"/> for forwarding <c>[DistributedEvent]</c> messages.</summary>
      public IPipelineBuilder UseExternalEventBridge<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TBridge>()
         where TBridge : class, IExternalEventBridge
         => ReplaceSingleton<IExternalEventBridge, TBridge>(builder);

      /// <summary>Replaces the <see cref="TimeProvider"/> used for auth token expiry, rate limits, timeouts, idempotency, and timing.</summary>
      public IPipelineBuilder UseTimeProvider(TimeProvider timeProvider)
         => ReplaceSingleton(builder, timeProvider);
   }

   private static IPipelineBuilder ReplaceSingleton<TService>(IPipelineBuilder builder, TService instance)
      where TService : class
   {
      ArgumentNullException.ThrowIfNull(builder);
      ArgumentNullException.ThrowIfNull(instance);

      builder.Services.Replace(ServiceDescriptor.Singleton(instance));
      return builder;
   }

   private static IPipelineBuilder ReplaceSingleton<TService, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TImpl>(IPipelineBuilder builder)
      where TService : class
      where TImpl : class, TService
   {
      ArgumentNullException.ThrowIfNull(builder);

      builder.Services.Replace(ServiceDescriptor.Singleton<TService, TImpl>());
      return builder;
   }
}
