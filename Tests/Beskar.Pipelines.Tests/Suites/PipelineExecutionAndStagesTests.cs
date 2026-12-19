using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Dispatch;
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class PipelineExecutionAndStagesTests
{
   [Test]
   public async Task DependencyInjectionValidatesScopesAndBuildCleanly()
   {
      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "di-validation-signing-secret-32b!")
         .UseLocalization(o => o.SupportedLanguages = ["en", "de", "es"])
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var ping = await dispatcher.SendAsync(new TestPingQuery(41), new InMemoryTransportContext());

      await Assert.That(ping).IsEqualTo(42);
   }

   [Test]
   public async Task ProtectedCommandEnforcesValidationAuthRolesScopesAndRateLimits()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();

      var unauthInvalid = await dispatcher.SendAsync(new TestProtectedCommand(0), new InMemoryTransportContext().WithMetadata("Accept-Language", "de"));
      await Assert.That(unauthInvalid.IsFailure).IsTrue();
      await Assert.That(unauthInvalid.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);

      var anon = await dispatcher.SendAsync(new TestProtectedCommand(10), new InMemoryTransportContext());
      await Assert.That(anon.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);

      var memberToken = auth.IssueToken(new PipelinePrincipal("u-member", "M", "t1", ["member"], ["orders:write"], clock.GetUtcNow().AddHours(1)));
      var wrongRole = await dispatcher.SendAsync(new TestProtectedCommand(10), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {memberToken}"));
      await Assert.That(wrongRole.Error.Kind).IsEqualTo(PipelineErrorKind.Forbidden);

      var missingScopeToken = auth.IssueToken(new PipelinePrincipal("u-admin-ns", "A", "t1", ["admin"], ["orders:read"], clock.GetUtcNow().AddHours(1)));
      var wrongScope = await dispatcher.SendAsync(new TestProtectedCommand(10), new InMemoryTransportContext().WithCookie("beskar_sid", missingScopeToken));
      await Assert.That(wrongScope.Error.Kind).IsEqualTo(PipelineErrorKind.Forbidden);

      var adminToken = auth.IssueToken(new PipelinePrincipal("u-admin", "A", "t1", ["admin"], ["orders:write"], clock.GetUtcNow().AddHours(1)));

      var invalid = await dispatcher.SendAsync(new TestProtectedCommand(0), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {adminToken}").WithMetadata("Accept-Language", "de"));
      await Assert.That(invalid.IsFailure).IsTrue();
      await Assert.That(invalid.Error.Kind).IsEqualTo(PipelineErrorKind.Validation);

      var ok1 = await dispatcher.SendAsync(new TestProtectedCommand(10), new InMemoryTransportContext().WithMetadata("X-Session-Token", adminToken));
      var ok2 = await dispatcher.SendAsync(new TestProtectedCommand(15), new InMemoryTransportContext().WithCookie("beskar_sid", adminToken));
      var limited = await dispatcher.SendAsync(new TestProtectedCommand(20), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {adminToken}"));

      await Assert.That(ok1.Value).IsEqualTo(20);
      await Assert.That(ok2.Value).IsEqualTo(30);
      await Assert.That(limited.Error.Kind).IsEqualTo(PipelineErrorKind.RateLimited);
      await Assert.That(limited.Error.RetryAfterSeconds).IsNotNull();
   }

   [Test]
   public async Task IdempotencyReplaysSuccessAndAbandonsTransientFailures()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var handler = scope.ServiceProvider.GetRequiredService<TestIdempotentHandler>();

      var missingKey = await dispatcher.SendAsync(new TestIdempotentCommand(false), new InMemoryTransportContext());
      await Assert.That(missingKey.Error.Kind).IsEqualTo(PipelineErrorKind.Validation);

      var failTransport = new InMemoryTransportContext().WithMetadata("Idempotency-Key", "k-transient");
      var failed = await dispatcher.SendAsync(new TestIdempotentCommand(true), failTransport);
      await Assert.That(failed.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);

      var retryAfterTransient = new InMemoryTransportContext().WithMetadata("Idempotency-Key", "k-transient");
      var recovered = await dispatcher.SendAsync(new TestIdempotentCommand(false), retryAfterTransient);
      await Assert.That(recovered.IsSuccess).IsTrue();
      await Assert.That(recovered.Value).IsEqualTo(2);

      var replayTransport = new InMemoryTransportContext().WithMetadata("Idempotency-Key", "k-transient");
      var replayed = await dispatcher.SendAsync(new TestIdempotentCommand(false), replayTransport);

      await Assert.That(replayed.Value).IsEqualTo(2);
      await Assert.That(handler.Invocations).IsEqualTo(2);
      await Assert.That(replayTransport.ResponseMetadata["X-Idempotent-Replay"]).IsEqualTo("true");
   }

   [Test]
   public async Task ResponseCacheVariesByLanguageAndPrincipalAndExpires()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var tokenA = auth.IssueToken(new PipelinePrincipal("u-a", "A", "t1", [], [], clock.GetUtcNow().AddHours(1)));
      var tokenB = auth.IssueToken(new PipelinePrincipal("u-b", "B", "t1", [], [], clock.GetUtcNow().AddHours(1)));

      var t1 = new InMemoryTransportContext().WithCookie("beskar_sid", tokenA).WithMetadata("Accept-Language", "en");
      var r1 = await dispatcher.SendAsync(new TestCachedQuery(7), t1);

      var t2 = new InMemoryTransportContext().WithCookie("beskar_sid", tokenA).WithMetadata("Accept-Language", "en");
      var r2 = await dispatcher.SendAsync(new TestCachedQuery(7), t2);

      var tDe = new InMemoryTransportContext().WithCookie("beskar_sid", tokenA).WithMetadata("Accept-Language", "de");
      var rDe = await dispatcher.SendAsync(new TestCachedQuery(7), tDe);

      var tUserB = new InMemoryTransportContext().WithCookie("beskar_sid", tokenB).WithMetadata("Accept-Language", "en");
      var rUserB = await dispatcher.SendAsync(new TestCachedQuery(7), tUserB);

      await Assert.That(r1.Value).IsEqualTo(r2.Value);
      await Assert.That(t2.ResponseMetadata["X-Cache"]).IsEqualTo("HIT");
      await Assert.That(rDe.Value).IsNotEqualTo(r1.Value);
      await Assert.That(rUserB.Value).IsNotEqualTo(r1.Value);

      clock.Advance(TimeSpan.FromSeconds(61));

      var tExpired = new InMemoryTransportContext().WithCookie("beskar_sid", tokenA).WithMetadata("Accept-Language", "en");
      var rExpired = await dispatcher.SendAsync(new TestCachedQuery(7), tExpired);

      await Assert.That(rExpired.Value).IsNotEqualTo(r1.Value);
      await Assert.That(tExpired.ResponseMetadata["X-Cache"]).IsEqualTo("MISS");
   }

   [Test]
   public async Task RetryStageRetriesTransientUnavailableAndStopsOnValidation()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);

      await using (var scope1 = provider.CreateAsyncScope())
      {
         var dispatcher = scope1.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
         var handler = scope1.ServiceProvider.GetRequiredService<TestFlakyHandler>();
         var ok = await dispatcher.SendAsync(new TestFlakyCommand(2), new InMemoryTransportContext());

         await Assert.That(ok.IsSuccess).IsTrue();
         await Assert.That(ok.Value).IsEqualTo(3);
         await Assert.That(handler.Attempts).IsEqualTo(3);
      }

      await using (var scope2 = provider.CreateAsyncScope())
      {
         var dispatcher = scope2.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
         var handler = scope2.ServiceProvider.GetRequiredService<TestFlakyHandler>();
         var val = await dispatcher.SendAsync(new TestFlakyCommand(2, UseValidationError: true), new InMemoryTransportContext());

         await Assert.That(val.Error.Kind).IsEqualTo(PipelineErrorKind.Validation);
         await Assert.That(handler.Attempts).IsEqualTo(1);
      }
   }

   [Test]
   public async Task TimeoutStageCancelsDeterministicallyWithFakeTimeProvider()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var pending = dispatcher.SendAsync(new TestSlowCommand(gate), new InMemoryTransportContext()).AsTask();

      clock.Advance(TimeSpan.FromMilliseconds(60));

      var result = await pending;

      await Assert.That(result.IsFailure).IsTrue();
      await Assert.That(result.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(result.Error.Code).IsEqualTo("pipeline.timeout");
   }

   [Test]
   public async Task ExceptionHandlingStageShieldsInternalDetailsAndNotifiesObserver()
   {
      var clock = new ManualTimeProvider();
      var observer = new RecordingExceptionObserver();
      await using var provider = BuildProvider(clock, observer: observer);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var result = await dispatcher.SendAsync(new TestThrowingCommand("sensitive-db-secret"), new InMemoryTransportContext());

      await Assert.That(result.IsFailure).IsTrue();
      await Assert.That(result.Error.Kind).IsEqualTo(PipelineErrorKind.Unexpected);
      await Assert.That(result.Error.Message.Contains("sensitive-db-secret", StringComparison.Ordinal)).IsFalse();
      await Assert.That(observer.Captured.Count).IsEqualTo(1);
   }

   [Test]
   public async Task SkipPipelineStageNamedPipelinesStreamsAndEventsWorkEndToEnd()
   {
      var clock = new ManualTimeProvider();
      var bridge = new RecordingExternalEventBridge();
      await using var provider = BuildProvider(clock, bridge: bridge);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var skipped = await dispatcher.SendAsync(new TestSkippedStageQuery(), new InMemoryTransportContext());
      await Assert.That(skipped.Value).IsEqualTo(string.Empty);

      var adminResult = await dispatcher.SendAsync(new TestNamedAdminCommand(), new InMemoryTransportContext());
      await Assert.That(adminResult.Value).IsEqualTo("applied");

      var items = new List<int>();

      await foreach (var item in dispatcher.StreamAsync(new TestStreamQuery(3), new InMemoryTransportContext()))
      {
         items.Add(item);
      }

      await Assert.That(items.SequenceEqual([10, 20, 30])).IsTrue();

      var ctx = dispatcher.RentContext(new InMemoryTransportContext(correlationId: "corr-ev"));

      try
      {
         await dispatcher.PublishAsync(new TestDomainEvent(5), ctx);
         await dispatcher.PublishParallelAsync(new TestDomainEvent(7), ctx);
      }
      finally
      {
         dispatcher.ReturnContext(ctx);
      }

      var hA = scope.ServiceProvider.GetRequiredService<TestDomainEventHandlerA>();
      var hB = scope.ServiceProvider.GetRequiredService<TestDomainEventHandlerB>();

      await Assert.That(hA.ReceivedSum).IsEqualTo(12);
      await Assert.That(hB.ReceivedCount).IsEqualTo(2);
      await Assert.That(bridge.Published.Count).IsEqualTo(2);
   }

   [Test]
   public async Task ContextPoolPreventsDoubleReturnCorruption()
   {
      var clock = new ManualTimeProvider();
      var pool = new PipelineContextPool(clock, 4);
      var ctx = pool.Rent(new InMemoryTransportContext(correlationId: "c1"));

      pool.Return(ctx);
      pool.Return(ctx);

      var r1 = pool.Rent(new InMemoryTransportContext(correlationId: "c2"));
      var r2 = pool.Rent(new InMemoryTransportContext(correlationId: "c3"));

      await Assert.That(ReferenceEquals(r1, r2)).IsFalse();
   }

   private static ServiceProvider BuildProvider(
      ManualTimeProvider clock,
      RecordingExceptionObserver? observer = null,
      RecordingExternalEventBridge? bridge = null)
   {
      var services = new ServiceCollection();

      var builder = services
         .AddBeskarPipelines()
         .UseTimeProvider(clock)
         .UseHmacAuthentication(o => o.SecretKey = "core-suite-signing-secret-32bytes!")
         .UseLocalization(o => o.SupportedLanguages = ["en", "de", "es"]);

      if (observer is not null)
      {
         builder.UseExceptionObserver(observer);
      }

      if (bridge is not null)
      {
         builder.UseExternalEventBridge(bridge);
      }

      builder.AddGeneratedPipelineHandlers();

      return services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });
   }
}
