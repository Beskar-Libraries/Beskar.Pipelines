using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.DependencyInjection;
using Beskar.Audit.Sinks.DependencyInjection;
using Beskar.Audit.Sinks.Memory;
using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Audit.DependencyInjection;
using Beskar.Pipelines.Audit.Options;
using Beskar.Pipelines.Audit.Stages;
using Beskar.Pipelines.Audit.Tests.Fixtures;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Dispatch;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Audit.Tests.Suites;

public sealed class AuditMatrixAndEdgeCaseTests
{
   [Test]
   [MatrixDataSource]
   public async Task AuditStageDirectFactoryMatrixCoversOutcomePrivacyIdentityAndTenantScope(
      [Matrix("succeeded", "failed", "exception")] string outcome,
      [Matrix(true, false)] bool includeTokenId,
      [Matrix(true, false)] bool includeRemoteAddress,
      [Matrix(true, false)] bool authenticated,
      [Matrix(true, false)] bool hasTenant)
   {
      var auditServices = new ServiceCollection();
      auditServices.AddBeskarAudit().AddInMemorySink();
      await using var auditProvider = auditServices.BuildServiceProvider();

      var recorder = auditProvider.GetRequiredService<IAuditRecorder>();
      var sink = auditProvider.GetRequiredService<InMemoryAuditSink>();

      var options = new PipelineAuditOptions
      {
         IncludeTokenId = includeTokenId,
         IncludeRemoteAddress = includeRemoteAddress,
         DefaultCategory = "MatrixCat",
         TenantScopeType = "tenant",
         FallbackScopeType = "pipeline",
         DefaultScopeId = "global",
         AnonymousActorId = "anon-actor"
      };

      var stage = AuditStage<AuditedOrderCommand, PipelineResult<string>>.Create(recorder, options);
      var transport = new InMemoryTransportContext(remoteAddress: "10.9.8.7", correlationId: "corr-mx");
      var ctx = new PipelineContext();
      ctx.Initialize(transport, 0);

      if (authenticated)
      {
         ctx.Principal = new PipelinePrincipal(
            "actor-42",
            "Actor",
            hasTenant ? "tenant-77" : null,
            ["admin"],
            [],
            DateTimeOffset.UtcNow.AddHours(1),
            "jti-secret-99");
      }

      var cmd = new AuditedOrderCommand(
         "ORD-MX",
         10m,
         Fail: outcome == "failed",
         Throw: outcome == "exception");

      var next = new CommandHandlerInvoker<AuditedOrderCommand, PipelineResult<string>>(new AuditedOrderHandler());

      if (outcome == "exception")
      {
         await Assert.That(async () => await stage.ExecuteAsync(cmd, ctx, next, CancellationToken.None))
            .Throws<InvalidOperationException>();
      }
      else
      {
         var res = await stage.ExecuteAsync(cmd, ctx, next, CancellationToken.None);
         await Assert.That(res.IsSuccess).IsEqualTo(outcome == "succeeded");
      }

      var record = sink.Snapshot().Single();
      var serialized = string.Concat(record.PayloadJson, record.ExtraJson);
      var expectTenantScope = authenticated && hasTenant;

      await Assert.That(record.EventCode).IsEqualTo("orders.create");
      await Assert.That(record.ScopeType).IsEqualTo(expectTenantScope ? "tenant" : "pipeline");
      await Assert.That(record.ScopeId).IsEqualTo(expectTenantScope ? "tenant-77" : "global");
      await Assert.That(record.ActorId).IsEqualTo(authenticated ? "actor-42" : "anon-actor");
      await Assert.That(record.TargetId).IsEqualTo("ORD-MX");
      await Assert.That(serialized.Contains("jti-secret-99", StringComparison.Ordinal)).IsEqualTo(authenticated && includeTokenId);
      await Assert.That(serialized.Contains("10.9.8.7", StringComparison.Ordinal)).IsEqualTo(includeRemoteAddress);

      var expectedSeverity = outcome switch
      {
         "exception" => options.UnhandledExceptionSeverity,
         "failed" => options.FailureSeverity,
         _ => AuditSeverity.Notice
      };

      await Assert.That(record.Severity).IsEqualTo(expectedSeverity);
   }

   [Test]
   [MatrixDataSource]
   public async Task AuditedAttributeStoresAllConfiguredPropertiesCleanly(
      [Matrix(true, false)] bool recordFailures,
      [Matrix(true, false)] bool recordExceptions,
      [Matrix(AuditSeverity.Info, AuditSeverity.Notice, AuditSeverity.Warning, AuditSeverity.Critical)] AuditSeverity severity)
   {
      var attr = new AuditedAttribute("evt.custom")
      {
         Category = "SecCat",
         ScopeType = "workspace",
         Severity = severity,
         RecordFailures = recordFailures,
         RecordExceptions = recordExceptions
      };

      await Assert.That(attr.EventCode).IsEqualTo("evt.custom");
      await Assert.That(attr.Category).IsEqualTo("SecCat");
      await Assert.That(attr.ScopeType).IsEqualTo("workspace");
      await Assert.That(attr.Severity).IsEqualTo(severity);
      await Assert.That(attr.RecordFailures).IsEqualTo(recordFailures);
      await Assert.That(attr.RecordExceptions).IsEqualTo(recordExceptions);
   }

   [Test]
   [Arguments("default")]
   [Arguments("configured")]
   [Arguments("direct-recorder")]
   [Arguments("direct-recorder-configured")]
   public async Task AuditPipelineBuilderExtensionsAllOverloadsWireUnderStrictValidation(string mode)
   {
      var auditServices = new ServiceCollection();
      auditServices.AddBeskarAudit().AddInMemorySink();
      await using var auditProvider = auditServices.BuildServiceProvider();
      var directRecorder = auditProvider.GetRequiredService<IAuditRecorder>();

      var services = new ServiceCollection();
      services.AddBeskarAudit().AddInMemorySink();
      var builder = services.AddBeskarPipelines();

      switch (mode)
      {
         case "default":
            builder.UseBeskarAudit();
            break;

         case "configured":
            builder.UseBeskarAudit(o => o.DefaultCategory = "Custom");
            break;

         case "direct-recorder":
            builder.UseBeskarAudit(directRecorder);
            break;

         case "direct-recorder-configured":
            builder.UseBeskarAudit(directRecorder, o => o.FailClosed = false);
            break;
      }

      builder.AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var res = await dispatcher.SendAsync(new AuditedCriticalCommand(), new InMemoryTransportContext());

      await Assert.That(res.IsSuccess).IsTrue();
   }

   [Test]
   public async Task AuditStageAndBuilderValidateNullArguments()
   {
      var services = new ServiceCollection();
      var builder = services.AddBeskarPipelines();

      await Assert.That(() => builder.UseBeskarAudit((IAuditRecorder)null!)).Throws<ArgumentNullException>();
      await Assert.That(() => ((IPipelineBuilder)null!).UseBeskarAudit()).Throws<ArgumentNullException>();
      await Assert.That(() => new AuditStage<AuditedCriticalCommand, PipelineResult<PipelineUnit>>(null!)).Throws<ArgumentNullException>();
      await Assert.That(() => new AuditAuthorizationStage<AuditedCriticalCommand, PipelineResult<PipelineUnit>>(null!)).Throws<ArgumentNullException>();
      await Assert.That(() => AuditStage<AuditedCriticalCommand, PipelineResult<PipelineUnit>>.Create(null!)).Throws<ArgumentNullException>();
   }
}
