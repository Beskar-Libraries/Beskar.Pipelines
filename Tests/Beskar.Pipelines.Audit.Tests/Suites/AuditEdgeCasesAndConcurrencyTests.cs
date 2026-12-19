using System.Globalization;
using Beskar.Audit.Contracts.Enums;
using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.Contracts.Models;
using Beskar.Audit.DependencyInjection;
using Beskar.Audit.Integrity;
using Beskar.Audit.Sinks.DependencyInjection;
using Beskar.Audit.Sinks.Memory;
using Beskar.Pipelines.Audit.DependencyInjection;
using Beskar.Pipelines.Audit.Tests.Fixtures;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Dispatch;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beskar.Pipelines.Audit.Tests.Suites;

public sealed class AuditEdgeCasesAndConcurrencyTests
{
   [Test]
   public async Task CancelledTokenStillPersistsAuditRecordForCompliance()
   {
      var services = new ServiceCollection();
      services.AddBeskarAudit().AddInMemorySink();
      services.AddBeskarPipelines().UseBeskarAudit().AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var sink = provider.GetRequiredService<InMemoryAuditSink>();
      using var cts = new CancellationTokenSource();
      cts.Cancel();

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var okRes = await dispatcher.SendAsync(new AuditedCancelableCommand(ThrowCanceled: false), new InMemoryTransportContext(), cts.Token);
      await Assert.That(okRes.IsSuccess).IsTrue();

      await Assert.That(async () =>
         await dispatcher.SendAsync(new AuditedCancelableCommand(ThrowCanceled: true), new InMemoryTransportContext(), cts.Token))
         .Throws<OperationCanceledException>();

      var records = sink.Snapshot();
      await Assert.That(records.Count).IsEqualTo(2);
      await Assert.That(records[0].EventCode).IsEqualTo("cancel.op");
      await Assert.That(records[1].EventCode).IsEqualTo("cancel.op");
      await Assert.That(records[1].Severity).IsEqualTo(AuditSeverity.Critical);
   }

   [Test]
   public async Task ExplicitScopeTypeOverrideAndPrivacyFlagsControlSerializedFields()
   {
      var redactedServices = new ServiceCollection();
      redactedServices.AddBeskarAudit().AddInMemorySink();
      redactedServices
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "audit-privacy-secret-key-32bytes")
         .UseBeskarAudit(o =>
         {
            o.IncludeTokenId = false;
            o.IncludeRemoteAddress = false;
         })
         .AddGeneratedPipelineHandlers();

      await using (var provider = redactedServices.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }))
      {
         var auth = provider.GetRequiredService<ITokenAuthenticator>();
         var sink = provider.GetRequiredService<InMemoryAuditSink>();
         var token = auth.IssueToken(new PipelinePrincipal("u-priv", "Priv", "org-42", [], [], DateTimeOffset.UtcNow.AddHours(1), "secret-jti"));

         await using var scope = provider.CreateAsyncScope();
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

         var res = await dispatcher.SendAsync(
            new AuditedScopedIdempotentCommand("ok"),
            new InMemoryTransportContext(remoteAddress: "192.168.1.99").WithMetadata("Authorization", $"Bearer {token}"));

         await Assert.That(res.IsSuccess).IsTrue();

         var record = sink.Snapshot().Single();
         var serialized = string.Concat(record.PayloadJson, record.ExtraJson);
         await Assert.That(record.ScopeType).IsEqualTo("org");
         await Assert.That(record.ScopeId).IsEqualTo("org-42");
         await Assert.That(serialized.Contains("secret-jti", StringComparison.Ordinal)).IsFalse();
         await Assert.That(serialized.Contains("192.168.1.99", StringComparison.Ordinal)).IsFalse();
      }

      var fullServices = new ServiceCollection();
      fullServices.AddBeskarAudit().AddInMemorySink();
      fullServices
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "audit-privacy-secret-key-32bytes")
         .UseBeskarAudit(o =>
         {
            o.IncludeTokenId = true;
            o.IncludeRemoteAddress = true;
         })
         .AddGeneratedPipelineHandlers();

      await using (var provider = fullServices.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }))
      {
         var auth = provider.GetRequiredService<ITokenAuthenticator>();
         var sink = provider.GetRequiredService<InMemoryAuditSink>();
         var token = auth.IssueToken(new PipelinePrincipal("u-priv", "Priv", "org-42", [], [], DateTimeOffset.UtcNow.AddHours(1), "visible-jti"));

         await using var scope = provider.CreateAsyncScope();
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

         await dispatcher.SendAsync(
            new AuditedScopedIdempotentCommand("ok"),
            new InMemoryTransportContext(remoteAddress: "10.0.0.55").WithMetadata("Authorization", $"Bearer {token}"));

         var record = sink.Snapshot().Single();
         var serialized = string.Concat(record.PayloadJson, record.ExtraJson);
         await Assert.That(serialized.Contains("visible-jti", StringComparison.Ordinal)).IsTrue();
         await Assert.That(serialized.Contains("10.0.0.55", StringComparison.Ordinal)).IsTrue();
      }
   }

   [Test]
   public async Task NullMessageFormatterFallsBackToDefaultMessagesAcrossAllOutcomes()
   {
      var services = new ServiceCollection();
      services.AddBeskarAudit().AddInMemorySink();
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "audit-fallback-secret-key-32byte")
         .UseBeskarAudit(o => o.MessageFormatter = static _ => null)
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();
      var token = auth.IssueToken(new PipelinePrincipal("u-1", "A", "t1", ["admin"], [], DateTimeOffset.UtcNow.AddHours(1)));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      await dispatcher.SendAsync(new AuditedOrderCommand("O1", 10m), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));
      await dispatcher.SendAsync(new AuditedOrderCommand("O2", 10m, Fail: true), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));
      await dispatcher.SendAsync(new AuditedOrderCommand("O3", 10m, Throw: true), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));

      var records = sink.Snapshot();

      await Assert.That(records.Count).IsEqualTo(3);
      await Assert.That(records[0].Message is not null && records[0].Message!.StartsWith("Executed ", StringComparison.Ordinal)).IsTrue();
      await Assert.That(records[1].Message is not null && records[1].Message!.Contains("failed with", StringComparison.Ordinal)).IsTrue();
      await Assert.That(records[2].Message is not null && records[2].Message!.Contains("threw InvalidOperationException", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task HandlerThrowWithFailOpenThrowingSinkNotifiesErrorAndShieldsOriginalException()
   {
      Exception? observedAuditError = null;
      var services = new ServiceCollection();
      services.AddBeskarAudit();
      services.Replace(ServiceDescriptor.Singleton<IAuditSink, ThrowingAuditSink>());
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "audit-throw-failopen-key-32bytes")
         .UseBeskarAudit(o =>
         {
            o.FailClosed = false;
            o.OnAuditError = (_, ex) => observedAuditError = ex;
         })
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var token = auth.IssueToken(new PipelinePrincipal("u-1", "A", "t1", ["admin"], [], DateTimeOffset.UtcNow.AddHours(1)));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var res = await dispatcher.SendAsync(
         new AuditedOrderCommand("O-ERR", 1m, Throw: true),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));

      await Assert.That(res.Error.Kind).IsEqualTo(PipelineErrorKind.Unexpected);
      await Assert.That(observedAuditError).IsTypeOf<IOException>();
   }

   [Test]
   public async Task StagePrecedenceRecordsAuthorizationDenialsAndSkipsIdempotentReplaysAndCacheHits()
   {
      var services = new ServiceCollection();
      services.AddBeskarAudit().AddInMemorySink();
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "audit-precedence-secret-32bytes!")
         .UseBeskarAudit()
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();
      var token = auth.IssueToken(new PipelinePrincipal("u-1", "A", "t1", [], [], DateTimeOffset.UtcNow.AddHours(1)));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var unauth = await dispatcher.SendAsync(new AuditedScopedIdempotentCommand("no-auth"), new InMemoryTransportContext());
      await Assert.That(unauth.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
      await Assert.That(sink.Snapshot().Count).IsEqualTo(1);
      await Assert.That(sink.Snapshot()[0].Severity).IsEqualTo(AuditSeverity.Warning);

      var first = await dispatcher.SendAsync(
         new AuditedScopedIdempotentCommand("v1"),
         new InMemoryTransportContext()
            .WithMetadata("Authorization", $"Bearer {token}")
            .WithMetadata("Idempotency-Key", "aud-idem-1"));

      var replay = await dispatcher.SendAsync(
         new AuditedScopedIdempotentCommand("v1"),
         new InMemoryTransportContext()
            .WithMetadata("Authorization", $"Bearer {token}")
            .WithMetadata("Idempotency-Key", "aud-idem-1"));

      await Assert.That(first.IsSuccess).IsTrue();
      await Assert.That(replay.IsSuccess).IsTrue();
      await Assert.That(sink.Snapshot().Count).IsEqualTo(2);

      var miss = await dispatcher.SendAsync(new AuditedCachedQuery(7), new InMemoryTransportContext());
      var hit = await dispatcher.SendAsync(new AuditedCachedQuery(7), new InMemoryTransportContext());

      await Assert.That(miss.Value).IsEqualTo(70);
      await Assert.That(hit.Value).IsEqualTo(70);
      await Assert.That(sink.Snapshot().Count).IsEqualTo(3);
   }

   [Test]
   public async Task AuthorizationFailureAuditingRecordsUnauthorizedAndForbiddenAndRespectsOptOut()
   {
      var enabledServices = new ServiceCollection();
      enabledServices.AddBeskarAudit().AddInMemorySink();
      enabledServices
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "audit-auth-denial-secret-32bytes")
         .UseBeskarAudit(o => o.AuthorizationFailureSeverity = AuditSeverity.Critical)
         .AddGeneratedPipelineHandlers();

      await using (var provider = enabledServices.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }))
      {
         var auth = provider.GetRequiredService<ITokenAuthenticator>();
         var sink = provider.GetRequiredService<InMemoryAuditSink>();
         var userToken = auth.IssueToken(new PipelinePrincipal("u-member", "Member", "tenant-sec", ["member"], [], DateTimeOffset.UtcNow.AddHours(1)));
         var adminToken = auth.IssueToken(new PipelinePrincipal("u-admin", "Admin", "tenant-sec", ["admin"], [], DateTimeOffset.UtcNow.AddHours(1)));

         await using var scope = provider.CreateAsyncScope();
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

         var unauth = await dispatcher.SendAsync(new AuditedAdminCommand(), new InMemoryTransportContext());
         var forbidden = await dispatcher.SendAsync(
            new AuditedAdminCommand(),
            new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {userToken}"));

         var handlerForbidden = await dispatcher.SendAsync(
            new AuditedAdminCommand(ReturnForbidden: true),
            new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {adminToken}"));

         await Assert.That(unauth.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
         await Assert.That(forbidden.Error.Kind).IsEqualTo(PipelineErrorKind.Forbidden);
         await Assert.That(handlerForbidden.Error.Kind).IsEqualTo(PipelineErrorKind.Forbidden);

         var records = sink.Snapshot();
         await Assert.That(records.Count).IsEqualTo(3);
         await Assert.That(records[0].EventCode).IsEqualTo("admin.action");
         await Assert.That(records[0].ActorId).IsEqualTo("anonymous");
         await Assert.That(records[0].Severity).IsEqualTo(AuditSeverity.Critical);
         await Assert.That(records[1].EventCode).IsEqualTo("admin.action");
         await Assert.That(records[1].ActorId).IsEqualTo("u-member");
         await Assert.That(records[1].ScopeId).IsEqualTo("tenant-sec");
         await Assert.That(records[1].Severity).IsEqualTo(AuditSeverity.Critical);
         await Assert.That(records[2].ActorId).IsEqualTo("u-admin");
         await Assert.That(records[2].Severity).IsEqualTo(AuditSeverity.Warning);
      }

      var disabledServices = new ServiceCollection();
      disabledServices.AddBeskarAudit().AddInMemorySink();
      disabledServices
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "audit-auth-denial-secret-32bytes")
         .UseBeskarAudit(o => o.RecordAuthorizationFailures = false)
         .AddGeneratedPipelineHandlers();

      await using (var provider = disabledServices.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }))
      {
         var auth = provider.GetRequiredService<ITokenAuthenticator>();
         var sink = provider.GetRequiredService<InMemoryAuditSink>();
         var userToken = auth.IssueToken(new PipelinePrincipal("u-member", "Member", "tenant-sec", ["member"], [], DateTimeOffset.UtcNow.AddHours(1)));

         await using var scope = provider.CreateAsyncScope();
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

         var unauth = await dispatcher.SendAsync(new AuditedAdminCommand(), new InMemoryTransportContext());
         var forbidden = await dispatcher.SendAsync(
            new AuditedAdminCommand(),
            new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {userToken}"));

         await Assert.That(unauth.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
         await Assert.That(forbidden.Error.Kind).IsEqualTo(PipelineErrorKind.Forbidden);
         await Assert.That(sink.Snapshot().Count).IsEqualTo(0);
      }
   }

   [Test]
   public async Task AmbientRequestServicesSharesScopedAuditRecorderAndCanOptOutToIsolatedScope()
   {
      var innerServices = new ServiceCollection();
      innerServices.AddBeskarAudit().AddInMemorySink();
      await using var innerProvider = innerServices.BuildServiceProvider();
      var innerRecorder = innerProvider.GetRequiredService<IAuditRecorder>();
      var sink = innerProvider.GetRequiredService<InMemoryAuditSink>();

      var ambientServices = new ServiceCollection();
      ambientServices.AddScoped<IAuditRecorder>(_ => new ScopedAuditRecorderWrapper(innerRecorder));
      ambientServices
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "audit-ambient-scope-key-32bytes!")
         .UseBeskarAudit()
         .AddGeneratedPipelineHandlers();

      await using (var provider = ambientServices.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }))
      await using (var scope = provider.CreateAsyncScope())
      {
         var scopedRecorder = (ScopedAuditRecorderWrapper)scope.ServiceProvider.GetRequiredService<IAuditRecorder>();
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

         var ok = await dispatcher.SendAsync(new AuditedCriticalCommand(), new InMemoryTransportContext());
         var denied = await dispatcher.SendAsync(new AuditedAdminCommand(), new InMemoryTransportContext());

         await Assert.That(ok.IsSuccess).IsTrue();
         await Assert.That(denied.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
         await Assert.That(scopedRecorder.RawRecordCount).IsEqualTo(2);
      }

      var isolatedServices = new ServiceCollection();
      isolatedServices.AddScoped<IAuditRecorder>(_ => new ScopedAuditRecorderWrapper(innerRecorder));
      isolatedServices
         .AddBeskarPipelines()
         .UseBeskarAudit(o => o.UseAmbientRequestServices = false)
         .AddGeneratedPipelineHandlers();

      await using (var provider = isolatedServices.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }))
      await using (var scope = provider.CreateAsyncScope())
      {
         var scopedRecorder = (ScopedAuditRecorderWrapper)scope.ServiceProvider.GetRequiredService<IAuditRecorder>();
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

         var ok = await dispatcher.SendAsync(new AuditedCriticalCommand(), new InMemoryTransportContext());

         await Assert.That(ok.IsSuccess).IsTrue();
         await Assert.That(scopedRecorder.RawRecordCount).IsEqualTo(0);
      }

      await Assert.That(sink.Snapshot().Count).IsEqualTo(3);
   }

   [Test]
   public async Task PreDispatchAuthorizationFailureObserverRecordsAuditedRequestsOnly()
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
      var ctx = new PipelineContext();
      ctx.Initialize(new InMemoryTransportContext(correlationId: "pre-auth-1"), 0);

      await PipelineContextHelper.NotifyAuthorizationFailureAsync<AuditedAdminCommand>(
         ctx,
         scope.ServiceProvider,
         nameof(AuditedAdminCommand),
         PipelineError.Unauthorized("auth.unauthorized", "Unauthorized."),
         CancellationToken.None);

      await PipelineContextHelper.NotifyAuthorizationFailureAsync<UnauditedQuery>(
         ctx,
         scope.ServiceProvider,
         nameof(UnauditedQuery),
         PipelineError.Unauthorized("auth.unauthorized", "Unauthorized."),
         CancellationToken.None);

      var records = sink.Snapshot();
      await Assert.That(records.Count).IsEqualTo(1);
      await Assert.That(records[0].EventCode).IsEqualTo("admin.action");
      await Assert.That(records[0].Severity).IsEqualTo(AuditSeverity.Warning);
   }

   [Test]
   public async Task ConcurrentAuditedExecutionsMaintainValidUnbrokenSha256HashChain()
   {
      var services = new ServiceCollection();
      services.AddBeskarAudit(o => o.HashChainMode = AuditHashChainMode.InRecorder).AddInMemorySink();
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "audit-concurrency-secret-32bytes")
         .UseBeskarAudit()
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();
      var token = auth.IssueToken(new PipelinePrincipal("u-conc", "Conc", "tenant-chain", ["admin"], [], DateTimeOffset.UtcNow.AddHours(1)));

      await Parallel.ForEachAsync(Enumerable.Range(0, 32), async (i, ct) =>
      {
         await using var scope = provider.CreateAsyncScope();
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
         var res = await dispatcher.SendAsync(
            new AuditedOrderCommand(string.Create(CultureInfo.InvariantCulture, $"ORD-{i}"), i + 1),
            new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"),
            ct);

         if (!res.IsSuccess)
         {
            throw new InvalidOperationException($"Expected success for {i}");
         }
      });

      var records = sink.Snapshot().OrderBy(static r => r.ScopeSequence.Value).ToList();
      var verified = await AuditChainVerifier.VerifyAsync(ToAsyncEnumerable(records));

      await Assert.That(records.Count).IsEqualTo(32);
      await Assert.That(verified.IsValid).IsTrue();
      await Assert.That(verified.VerifiedCount).IsEqualTo(32);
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
