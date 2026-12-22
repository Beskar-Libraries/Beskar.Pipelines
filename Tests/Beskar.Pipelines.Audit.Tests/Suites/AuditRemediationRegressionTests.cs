using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.DependencyInjection;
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

namespace Beskar.Pipelines.Audit.Tests.Suites;

public sealed class AuditRemediationRegressionTests
{
   [Test]
   public async Task FailedAndThrowingHandlersUseIsolatedAuditScopeInsteadOfAmbientRequestScope()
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
         .UseHmacAuthentication(o => o.SecretKey = "audit-iso-scope-secret-32bytes!!")
         .UseBeskarAudit()
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var token = auth.IssueToken(new PipelinePrincipal("u-iso", "Iso", "t1", ["admin"], [], DateTimeOffset.UtcNow.AddHours(1)));

      await using var scope = provider.CreateAsyncScope();
      var ambientRecorder = (ScopedAuditRecorderWrapper)scope.ServiceProvider.GetRequiredService<IAuditRecorder>();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var ok = await dispatcher.SendAsync(
         new AuditedOrderCommand("ORD-OK", 10m),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));

      var failed = await dispatcher.SendAsync(
         new AuditedOrderCommand("ORD-FAIL", 10m, Fail: true),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));

      var threw = await dispatcher.SendAsync(
         new AuditedOrderCommand("ORD-BOOM", 10m, Throw: true),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));

      await Assert.That(ok.IsSuccess).IsTrue();
      await Assert.That(failed.IsFailure).IsTrue();
      await Assert.That(threw.Error.Kind).IsEqualTo(PipelineErrorKind.Unexpected);
      await Assert.That(ambientRecorder.RawRecordCount).IsEqualTo(1);
      await Assert.That(sink.Snapshot().Count).IsEqualTo(3);
   }

   [Test]
   public async Task IdempotentReplayOfForbiddenHandlerDoesNotEmitPhantomDuplicateAuditRecord()
   {
      var services = new ServiceCollection();
      services.AddBeskarAudit().AddInMemorySink();
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "audit-idem-replay-secret-32byte!")
         .UseBeskarAudit()
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var sink = provider.GetRequiredService<InMemoryAuditSink>();
      var token = auth.IssueToken(new PipelinePrincipal("u-rep", "Rep", "t1", ["member"], [], DateTimeOffset.UtcNow.AddHours(1)));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var first = await dispatcher.SendAsync(
         new AuditedIdempotentForbiddenCommand("k"),
         new InMemoryTransportContext()
            .WithMetadata("Authorization", $"Bearer {token}")
            .WithMetadata("Idempotency-Key", "idem-forbid-1"));

      var replay = await dispatcher.SendAsync(
         new AuditedIdempotentForbiddenCommand("k"),
         new InMemoryTransportContext()
            .WithMetadata("Authorization", $"Bearer {token}")
            .WithMetadata("Idempotency-Key", "idem-forbid-1"));

      await Assert.That(first.Error.Kind).IsEqualTo(PipelineErrorKind.Forbidden);
      await Assert.That(replay.Error.Kind).IsEqualTo(PipelineErrorKind.Forbidden);
      await Assert.That(sink.Snapshot().Count).IsEqualTo(1);
   }

   [Test]
   public async Task AuditAuthorizationStagePreservesRevokedPrincipalIdentityAndDoesNotLeakNestedFlag()
   {
      var services = new ServiceCollection();
      services.AddBeskarAudit().AddInMemorySink();
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "audit-revoked-id-secret-32bytes!")
         .UseBeskarAudit()
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var sink = provider.GetRequiredService<InMemoryAuditSink>();
      var revocations = provider.GetRequiredService<ITokenRevocationStore>();
      revocations.Revoke("tok-revoked-actor", DateTimeOffset.UtcNow.AddHours(1));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var ctx = dispatcher.RentContext(new InMemoryTransportContext());
      ctx.Principal = new PipelinePrincipal("u-revoked", "Revoked", "tenant-sec", ["admin"], [], DateTimeOffset.UtcNow.AddHours(1), "tok-revoked-actor");

      try
      {
         var denied = await dispatcher.SendAsync(new AuditedAdminCommand(), ctx);
         await Assert.That(denied.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);

         var innerDenied = await dispatcher.SendAsync(new AuditedAdminCommand(), ctx);
         await Assert.That(innerDenied.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
      }
      finally
      {
         dispatcher.ReturnContext(ctx);
      }

      var records = sink.Snapshot();
      await Assert.That(records.Count).IsEqualTo(2);
      await Assert.That(records[0].ActorId).IsEqualTo("u-revoked");
      await Assert.That(records[0].ScopeId).IsEqualTo("tenant-sec");
      await Assert.That(records[1].ActorId).IsEqualTo("anonymous");
   }

   [Test]
   public async Task MidWriteClientDisconnectGrantsPostCancellationWriteTimeoutGracePeriod()
   {
      var innerServices = new ServiceCollection();
      innerServices.AddBeskarAudit().AddInMemorySink();
      await using var innerProvider = innerServices.BuildServiceProvider();
      var innerRecorder = innerProvider.GetRequiredService<IAuditRecorder>();
      var sink = innerProvider.GetRequiredService<InMemoryAuditSink>();

      var writeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var allowComplete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var delayedRecorder = new DelayedInspectingAuditRecorder(innerRecorder, writeStarted, allowComplete);

      var stage = AuditStage<AuditedCriticalCommand, PipelineResult<PipelineUnit>>.Create(
         delayedRecorder,
         new PipelineAuditOptions { PostCancellationWriteTimeout = TimeSpan.FromSeconds(5) });

      var ctx = new PipelineContext();
      ctx.Initialize(new InMemoryTransportContext(), 0);
      var next = new AuditThrowingNext<AuditedCriticalCommand, PipelineResult<PipelineUnit>>(static () => ValueTask.FromResult(PipelineUnit.Ok));

      using var requestCts = new CancellationTokenSource();
      var runTask = stage.ExecuteAsync(new AuditedCriticalCommand(), ctx, next, requestCts.Token).AsTask();

      await writeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
      requestCts.Cancel();
      allowComplete.TrySetResult();

      var res = await runTask.WaitAsync(TimeSpan.FromSeconds(5));

      await Assert.That(res.IsSuccess).IsTrue();
      await Assert.That(delayedRecorder.ObservedToken.CanBeCanceled).IsTrue();
      await Assert.That(delayedRecorder.WasCanceledDuringWrite).IsFalse();
      await Assert.That(sink.Snapshot().Count).IsEqualTo(1);
   }
}
