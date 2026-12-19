using Beskar.Audit.Contracts.Interfaces;
using Beskar.Pipelines.Audit.Internal;
using Beskar.Pipelines.Audit.Options;
using Beskar.Pipelines.Audit.Stages;
using Beskar.Pipelines.Contracts.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beskar.Pipelines.Audit.DependencyInjection;

/// <summary>
/// Fluent <see cref="IPipelineBuilder"/> extensions enabling automatic <c>Beskar.Audit</c> compliance recording for <c>[Audited]</c> requests.
/// </summary>
public static class AuditPipelineBuilderExtensions
{
   extension(IPipelineBuilder builder)
   {
      /// <summary>Registers <see cref="AuditStage{TRequest, TResponse}"/> resolving <see cref="IAuditRecorder"/> safely from DI (supports both singleton and scoped audit sinks).</summary>
      public IPipelineBuilder UseBeskarAudit(Action<PipelineAuditOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(builder);

         var options = new PipelineAuditOptions();
         configure?.Invoke(options);

         builder.Services.Replace(ServiceDescriptor.Singleton(options));
         builder.Services.TryAddScoped<AuditRecorderRegistrationGuard>();
         builder.Services.TryAddSingleton(typeof(AuditAuthorizationStage<,>));
         builder.Services.TryAddSingleton(typeof(AuditStage<,>));
         builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IPipelineAuthorizationFailureObserver, AuditAuthorizationFailureObserver>());

         return builder;
      }

      /// <summary>Registers <see cref="AuditStage{TRequest, TResponse}"/> bound directly to a singleton <see cref="IAuditRecorder"/> instance with zero per-request scope allocation.</summary>
      public IPipelineBuilder UseBeskarAudit(
         IAuditRecorder recorder,
         Action<PipelineAuditOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(builder);
         ArgumentNullException.ThrowIfNull(recorder);

         var options = new PipelineAuditOptions
         {
            DirectRecorder = recorder
         };

         configure?.Invoke(options);

         builder.Services.RemoveAll<AuditRecorderRegistrationGuard>();
         builder.Services.Replace(ServiceDescriptor.Singleton(options));
         builder.Services.TryAddSingleton(typeof(AuditAuthorizationStage<,>));
         builder.Services.TryAddSingleton(typeof(AuditStage<,>));
         builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IPipelineAuthorizationFailureObserver, AuditAuthorizationFailureObserver>());

         return builder;
      }
   }
}
