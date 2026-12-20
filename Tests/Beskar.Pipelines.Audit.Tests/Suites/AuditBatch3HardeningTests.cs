using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.DependencyInjection;
using Beskar.Audit.Sinks.DependencyInjection;
using Beskar.Audit.Sinks.Memory;
using Beskar.Pipelines.Audit.DependencyInjection;
using Beskar.Pipelines.Audit.Enums;
using Beskar.Pipelines.Audit.Options;
using Beskar.Pipelines.Audit.Stages;
using Beskar.Pipelines.Audit.Tests.Fixtures;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beskar.Pipelines.Audit.Tests.Suites;

public sealed class AuditBatch3HardeningTests
{
   [Test]
   public async Task AuditStageDoesNotDoubleRecordOrEmitFalseCriticalWhenSinkFailsAfterSucceededHandler()
   {
      var sink = new CountingThrowingAuditSink();
      var services = new ServiceCollection();
      services.AddBeskarAudit();
      services.Replace(ServiceDescriptor.Singleton<IAuditSink>(sink));
      services
         .AddBeskarPipelines()
         .UseBeskarAudit(o => o.FailClosed = true)
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var result = await dispatcher.SendAsync(new AuditedCriticalCommand(), new InMemoryTransportContext());

      await Assert.That(result.IsFailure).IsTrue();
      await Assert.That(result.Error.Kind).IsEqualTo(PipelineErrorKind.Unexpected);
      await Assert.That(sink.WriteCalls).IsEqualTo(1);
   }

   [Test]
   public async Task AuditStagePreservesOriginalHandlerExceptionWhenAuditAlsoFailsClosed()
   {
      var sink = new CountingThrowingAuditSink();
      var services = new ServiceCollection();
      services.AddBeskarAudit();
      services.Replace(ServiceDescriptor.Singleton<IAuditSink>(sink));
      services
         .AddBeskarPipelines()
         .UseBeskarAudit(o => o.FailClosed = true);

      await using var provider = services.BuildServiceProvider();
      var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
      var options = provider.GetRequiredService<PipelineAuditOptions>();
      var stage = new AuditStage<AuditedCriticalCommand, PipelineResult<PipelineUnit>>(scopeFactory, options);

      var context = new PipelineContext();
      context.Initialize(new InMemoryTransportContext(), 0);
      context.RequestName = nameof(AuditedCriticalCommand);

      var next = new AuditThrowingNext<AuditedCriticalCommand, PipelineResult<PipelineUnit>>(
         static () => throw new InvalidOperationException("domain-boom"));

      AggregateException? captured = null;

      try
      {
         await stage.ExecuteAsync(new AuditedCriticalCommand(), context, next, CancellationToken.None);
      }
      catch (AggregateException agg)
      {
         captured = agg;
      }

      await Assert.That(captured).IsNotNull();
      await Assert.That(captured!.InnerExceptions.Count).IsEqualTo(2);
      await Assert.That(captured.InnerExceptions[0]).IsTypeOf<InvalidOperationException>();
      await Assert.That(captured.InnerExceptions[1]).IsTypeOf<IOException>();
      await Assert.That(sink.WriteCalls).IsEqualTo(1);
   }

   [Test]
   public async Task AuditStageFailOpenShieldsThrowingAuditTargetIdMessageFormatterAndOnAuditError()
   {
      var services = new ServiceCollection();
      services.AddBeskarAudit().AddInMemorySink();

      var onErrorCalls = 0;
      services
         .AddBeskarPipelines()
         .UseBeskarAudit(o =>
         {
            o.FailClosed = false;
            o.MessageFormatter = static _ => throw new InvalidOperationException("formatter-boom");
            o.OnAuditError = (_, _) =>
            {
               onErrorCalls++;
               throw new InvalidOperationException("callback-boom");
            };
         })
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var targetFail = await dispatcher.SendAsync(new ThrowingTargetIdCommand(), new InMemoryTransportContext());
      var formatterFail = await dispatcher.SendAsync(new AuditedCriticalCommand(), new InMemoryTransportContext());

      await Assert.That(targetFail.IsSuccess).IsTrue();
      await Assert.That(targetFail.Value).IsEqualTo(7);
      await Assert.That(formatterFail.IsSuccess).IsTrue();
      await Assert.That(onErrorCalls).IsEqualTo(2);
   }

   [Test]
   public async Task AuditStageConsumesSyncValueTaskSourceResultAndPopulatesFirstClassAmbientFields()
   {
      var vtsRecorder = new SyncValueTaskSourceAuditRecorder();
      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseBeskarAudit(vtsRecorder)
         .AddGeneratedPipelineHandlers();

      await using (var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      }))
      {
         await using var scope = provider.CreateAsyncScope();
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

         var res = await dispatcher.SendAsync(new AuditedCriticalCommand(), new InMemoryTransportContext());

         await Assert.That(res.IsSuccess).IsTrue();
         await Assert.That(vtsRecorder.GetResultCalls).IsEqualTo(1);
      }

      var ambientServices = new ServiceCollection();
      ambientServices.AddBeskarAudit().AddInMemorySink();
      ambientServices
         .AddBeskarPipelines()
         .UseBeskarAudit(o => o.IncludeRemoteAddress = true)
         .AddGeneratedPipelineHandlers();

      await using (var provider = ambientServices.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      }))
      {
         var sink = provider.GetRequiredService<InMemoryAuditSink>();
         await using var scope = provider.CreateAsyncScope();
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

         var transport = new InMemoryTransportContext(remoteAddress: "203.0.113.9", correlationId: "corr-ambient-1")
            .WithMetadata("X-Lang", "de");

         var res = await dispatcher.SendAsync(new AuditedCriticalCommand(), transport);
         var records = sink.Snapshot();

         await Assert.That(res.IsSuccess).IsTrue();
         await Assert.That(records.Count).IsEqualTo(1);
         await Assert.That(records[0].CorrelationId).IsEqualTo("corr-ambient-1");
         await Assert.That(records[0].ClientIp).IsEqualTo("203.0.113.9");
      }

      var noIpServices = new ServiceCollection();
      noIpServices.AddBeskarAudit().AddInMemorySink();
      noIpServices
         .AddBeskarPipelines()
         .UseBeskarAudit(o => o.IncludeRemoteAddress = false)
         .AddGeneratedPipelineHandlers();

      await using (var provider = noIpServices.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      }))
      {
         var sink = provider.GetRequiredService<InMemoryAuditSink>();
         await using var scope = provider.CreateAsyncScope();
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

         await dispatcher.SendAsync(new AuditedCriticalCommand(), new InMemoryTransportContext(remoteAddress: "203.0.113.10"));
         var records = sink.Snapshot();

         await Assert.That(records.Count).IsEqualTo(1);
         await Assert.That(records[0].ClientIp).IsNull();
      }
   }

   [Test]
   public async Task AuditStageBoundsPostCancellationWriteAndSupportsCancellationSeverity()
   {
      var recorder = new SyncValueTaskSourceAuditRecorder();
      var options = new PipelineAuditOptions
      {
         CancellationSeverity = AuditSeverity.Warning,
         PostCancellationWriteTimeout = TimeSpan.FromSeconds(2)
      };

      var stage = AuditStage<AuditedCriticalCommand, PipelineResult<PipelineUnit>>.Create(recorder, options);
      var context = new PipelineContext();
      context.Initialize(new InMemoryTransportContext(), 0);

      using var cts = new CancellationTokenSource();
      cts.Cancel();

      var next = new AuditThrowingNext<AuditedCriticalCommand, PipelineResult<PipelineUnit>>(
         () => throw new OperationCanceledException(cts.Token));

      await Assert.That(async () =>
         await stage.ExecuteAsync(new AuditedCriticalCommand(), context, next, cts.Token))
         .Throws<OperationCanceledException>();

      await Assert.That(recorder.LastSeverity).IsEqualTo(AuditSeverity.Warning);
      await Assert.That(recorder.LastCancellationToken.CanBeCanceled).IsTrue();
   }

   [Test]
   public async Task UseBeskarAuditFailsValidateOnBuildWhenRecorderIsNotRegistered()
   {
      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseBeskarAudit()
         .AddGeneratedPipelineHandlers();

      await Assert.That(() => services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      })).Throws<AggregateException>();
   }

   [Test]
   public async Task DeriveDefaultEventCodeAvoidsDoubleUnderscoreAndOutcomeSupportsFastEnum()
   {
      var services = new ServiceCollection();
      services.AddBeskarAudit().AddInMemorySink();
      services
         .AddBeskarPipelines()
         .UseBeskarAudit()
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var sink = provider.GetRequiredService<InMemoryAuditSink>();
      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var res = await dispatcher.SendAsync(new My_OrderCommand(), new InMemoryTransportContext());
      var records = sink.Snapshot();

      await Assert.That(res.IsSuccess).IsTrue();
      await Assert.That(records.Count).IsEqualTo(1);
      await Assert.That(records[0].EventCode).IsEqualTo("pipeline.my_order");
      await Assert.That(PipelineAuditOutcome.Succeeded.ToFastString()).IsEqualTo("Succeeded");
      await Assert.That(PipelineAuditOutcome.Failed.ToFastString()).IsEqualTo("Failed");
      await Assert.That(PipelineAuditOutcome.Exception.ToFastString()).IsEqualTo("Exception");
   }

   [Test]
   public async Task AuditStagePreservesAuthenticatedActorAndTenantWhenHandlerClearsSession()
   {
      var services = new ServiceCollection();
      services.AddBeskarAudit().AddInMemorySink();
      await using var provider = services.BuildServiceProvider();

      var sink = provider.GetRequiredService<InMemoryAuditSink>();
      var recorder = provider.GetRequiredService<IAuditRecorder>();
      var options = new PipelineAuditOptions();
      var stage = AuditStage<AuditedCriticalCommand, PipelineResult<PipelineUnit>>.Create(recorder, options);

      var context = new PipelineContext();
      context.Initialize(new InMemoryTransportContext(), 0);
      context.Principal = new PipelinePrincipal(
         "usr-logout",
         "Logout User",
         "tenant-eu",
         ["member"],
         [],
         DateTimeOffset.UtcNow.AddHours(1),
         "tok-logout-1");

      var next = new AuditThrowingNext<AuditedCriticalCommand, PipelineResult<PipelineUnit>>(() =>
      {
         context.Principal = PipelinePrincipal.Anonymous;
         return ValueTask.FromResult(PipelineUnit.Ok);
      });

      var res = await stage.ExecuteAsync(new AuditedCriticalCommand(), context, next, CancellationToken.None);
      var records = sink.Snapshot();

      await Assert.That(res.IsSuccess).IsTrue();
      await Assert.That(context.IsAuthenticated).IsFalse();
      await Assert.That(records.Count).IsEqualTo(1);
      await Assert.That(records[0].ActorId).IsEqualTo("usr-logout");
      await Assert.That(records[0].ScopeType).IsEqualTo("tenant");
      await Assert.That(records[0].ScopeId).IsEqualTo("tenant-eu");
   }
}
