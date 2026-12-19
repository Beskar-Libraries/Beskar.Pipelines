using System.Globalization;
using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.Contracts.Models;
using Beskar.Audit.DependencyInjection;
using Beskar.Audit.Integrity;
using Beskar.Audit.Sinks.DependencyInjection;
using Beskar.Audit.Sinks.Memory;
using Beskar.Pipelines.Audit.DependencyInjection;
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

public sealed class AuditStageTests
{
   [Test]
   public async Task AuditedCommandRecordsActorTenantTargetCustomMessageAndVerifiesSha256Chain()
   {
      var services = new ServiceCollection();
      services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder).AddInMemorySink();
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "audit-test-signing-key-32-bytes!!")
         .UseBeskarAudit(o =>
         {
            o.MessageFormatter = e => string.Create(CultureInfo.InvariantCulture, $"CUSTOM:{e.EventCode}:{e.TargetId}:{e.Outcome}");
         })
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();
      var token = auth.IssueToken(new PipelinePrincipal("user-7", "Din", "tenant-a", ["admin"], [], DateTimeOffset.UtcNow.AddHours(1), "tok-7"));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var ok = await dispatcher.SendAsync(
         new AuditedOrderCommand("ORD-7", 150.25m),
         new InMemoryTransportContext(correlationId: "corr-7").WithMetadata("Authorization", $"Bearer {token}"));

      var fail = await dispatcher.SendAsync(
         new AuditedOrderCommand("ORD-8", 50m, Fail: true),
         new InMemoryTransportContext(correlationId: "corr-8").WithMetadata("Authorization", $"Bearer {token}"));

      var boom = await dispatcher.SendAsync(
         new AuditedOrderCommand("ORD-9", 10m, Throw: true),
         new InMemoryTransportContext(correlationId: "corr-9").WithMetadata("Authorization", $"Bearer {token}"));

      var unaudited = await dispatcher.SendAsync(new UnauditedQuery(), new InMemoryTransportContext());

      await Assert.That(ok.IsSuccess).IsTrue();
      await Assert.That(fail.Error.Kind).IsEqualTo(PipelineErrorKind.Conflict);
      await Assert.That(boom.Error.Kind).IsEqualTo(PipelineErrorKind.Unexpected);
      await Assert.That(unaudited.Value).IsEqualTo(7);

      var records = sink.Snapshot();

      await Assert.That(records.Count).IsEqualTo(3);
      await Assert.That(records[0].EventCode).IsEqualTo("orders.create");
      await Assert.That(records[0].ScopeType).IsEqualTo("tenant");
      await Assert.That(records[0].ScopeId).IsEqualTo("tenant-a");
      await Assert.That(records[0].ActorId).IsEqualTo("user-7");
      await Assert.That(records[0].TargetId).IsEqualTo("ORD-7");
      await Assert.That(records[0].Severity).IsEqualTo(AuditSeverity.Notice);
      await Assert.That(records[0].Message).IsEqualTo("CUSTOM:orders.create:ORD-7:Succeeded");
      await Assert.That(records[1].Severity).IsEqualTo(AuditSeverity.Warning);
      await Assert.That(records[2].Severity).IsEqualTo(AuditSeverity.Critical);

      var ordered = records.OrderBy(static r => r.ScopeSequence.Value).ToList();
      var verified = await AuditChainVerifier.VerifyAsync(ToAsyncEnumerable(ordered));

      await Assert.That(verified.IsValid).IsTrue();
      await Assert.That(verified.VerifiedCount).IsEqualTo(3);
   }

   [Test]
   public async Task AutoEventCodeDerivationCustomSeverityAndOptOutFlagsWork()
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

      await dispatcher.SendAsync(new AuditedAutoNamedHTTPCommand(Fail: true), new InMemoryTransportContext());
      await dispatcher.SendAsync(new AuditedAutoNamedHTTPCommand(Throw: true), new InMemoryTransportContext());
      await dispatcher.SendAsync(new AuditedAutoNamedHTTPCommand(), new InMemoryTransportContext());
      await dispatcher.SendAsync(new AuditedCriticalCommand(), new InMemoryTransportContext());

      var records = sink.Snapshot();

      await Assert.That(records.Count).IsEqualTo(2);
      await Assert.That(records[0].EventCode).IsEqualTo("pipeline.audited_auto_named_http");
      await Assert.That(records[0].ScopeType).IsEqualTo("pipeline");
      await Assert.That(records[0].ScopeId).IsEqualTo("global");
      await Assert.That(records[0].ActorId).IsEqualTo("anonymous");
      await Assert.That(records[1].EventCode).IsEqualTo("security.purge");
      await Assert.That(records[1].Severity).IsEqualTo(AuditSeverity.Critical);
   }

   [Test]
   public async Task ScopedAuditRecorderWorksUnderStrictValidateScopes()
   {
      var innerServices = new ServiceCollection();
      innerServices.AddBeskarAudit().AddInMemorySink();
      await using var innerProvider = innerServices.BuildServiceProvider();
      var innerRecorder = innerProvider.GetRequiredService<IAuditRecorder>();
      var sink = innerProvider.GetRequiredService<InMemoryAuditSink>();

      var services = new ServiceCollection();
      services.AddScoped<IAuditRecorder>(_ => new ScopedAuditRecorderWrapper(innerRecorder));
      services
         .AddBeskarPipelines()
         .UseBeskarAudit()
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var result = await dispatcher.SendAsync(new AuditedCriticalCommand(), new InMemoryTransportContext());

      await Assert.That(result.IsSuccess).IsTrue();
      await Assert.That(sink.Snapshot().Count).IsEqualTo(1);
   }

   [Test]
   public async Task FailClosedPropagatesSinkErrorsAndFailOpenNotifiesCallback()
   {
      var closedServices = new ServiceCollection();
      closedServices.AddBeskarAudit();
      closedServices.Replace(ServiceDescriptor.Singleton<IAuditSink, ThrowingAuditSink>());
      closedServices.AddBeskarPipelines().UseBeskarAudit(o => o.FailClosed = true).AddGeneratedPipelineHandlers();

      await using (var provider = closedServices.BuildServiceProvider())
      await using (var scope = provider.CreateAsyncScope())
      {
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
         var res = await dispatcher.SendAsync(new AuditedCriticalCommand(), new InMemoryTransportContext());

         await Assert.That(res.IsFailure).IsTrue();
         await Assert.That(res.Error.Kind).IsEqualTo(PipelineErrorKind.Unexpected);
      }

      Exception? observed = null;
      var openServices = new ServiceCollection();
      openServices.AddBeskarAudit();
      openServices.Replace(ServiceDescriptor.Singleton<IAuditSink, ThrowingAuditSink>());
      openServices
         .AddBeskarPipelines()
         .UseBeskarAudit(o =>
         {
            o.FailClosed = false;
            o.OnAuditError = (_, ex) => observed = ex;
         })
         .AddGeneratedPipelineHandlers();

      await using (var provider = openServices.BuildServiceProvider())
      await using (var scope = provider.CreateAsyncScope())
      {
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
         var res = await dispatcher.SendAsync(new AuditedCriticalCommand(), new InMemoryTransportContext());

         await Assert.That(res.IsSuccess).IsTrue();
         await Assert.That(observed).IsTypeOf<IOException>();
      }
   }

   [Test]
   public async Task DirectRecorderOverloadAndStaticFactoryRecordWithoutDiScope()
   {
      var auditServices = new ServiceCollection();
      auditServices.AddBeskarAudit().AddInMemorySink();
      await using var auditProvider = auditServices.BuildServiceProvider();
      var recorder = auditProvider.GetRequiredService<IAuditRecorder>();
      var sink = auditProvider.GetRequiredService<InMemoryAuditSink>();

      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseBeskarAudit(recorder)
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var result = await dispatcher.SendAsync(new AuditedCriticalCommand(), new InMemoryTransportContext());

      var manualStage = AuditStage<AuditedCriticalCommand, PipelineResult<PipelineUnit>>.Create(
         recorder,
         new PipelineAuditOptions { DefaultCategory = "Manual" });

      await Assert.That(result.IsSuccess).IsTrue();
      await Assert.That(manualStage).IsNotNull();
      await Assert.That(sink.Snapshot().Count).IsEqualTo(1);
   }

   private static async IAsyncEnumerable<AuditRecord> ToAsyncEnumerable(List<AuditRecord> list)
   {
      for (var i = 0; i < list.Count; i++)
      {
         yield return list[i];
      }

      await Task.CompletedTask;
   }
}
