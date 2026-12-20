using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Dispatch;
using Beskar.Pipelines.Stages;
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class StageCombinationsAndOrderingTests
{
   [Test]
   public async Task FullStageStackExecutesInExactDeterministicOrderAndNeverCachesErrors()
   {
      var clock = new ManualTimeProvider();
      var trace = new StageTraceLog();
      await using var provider = BuildProvider(clock, trace);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var handler = scope.ServiceProvider.GetRequiredService<TestFullComboHandler>();
      var adminToken = auth.IssueToken(new PipelinePrincipal("u-1", "Admin", "t1", ["admin"], [], clock.GetUtcNow().AddHours(1)));

      var unauthInvalid = await dispatcher.SendAsync(
         new TestFullComboCommand(-1),
         new InMemoryTransportContext());

      await Assert.That(unauthInvalid.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
      await Assert.That(handler.Calls).IsEqualTo(0);

      var badValidation = await dispatcher.SendAsync(
         new TestFullComboCommand(-1),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {adminToken}"));

      await Assert.That(badValidation.Error.Kind).IsEqualTo(PipelineErrorKind.Validation);
      await Assert.That(handler.Calls).IsEqualTo(0);

      handler.FailNextCall = true;

      var failResult = await dispatcher.SendAsync(
         new TestFullComboCommand(10),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {adminToken}"));

      await Assert.That(failResult.Error.Kind).IsEqualTo(PipelineErrorKind.Conflict);
      await Assert.That(handler.Calls).IsEqualTo(1);

      while (trace.Events.TryDequeue(out _))
      {
      }

      var okTransport = new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {adminToken}");
      var okResult = await dispatcher.SendAsync(new TestFullComboCommand(10), okTransport);

      await Assert.That(okResult.IsSuccess).IsTrue();
      await Assert.That(okResult.Value).IsEqualTo(12);
      await Assert.That(handler.Calls).IsEqualTo(2);
      await Assert.That(okTransport.ResponseMetadata["X-Cache"]).IsEqualTo("MISS");
      await Assert.That(trace.Events.SequenceEqual(["outer:before", "non-public-stage", "inner:before", "handler", "inner:after", "outer:after"])).IsTrue();
   }

   [Test]
   public async Task ShortCircuitBeforeRateLimitDoesNotConsumeRateLimitPermits()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var adminToken = auth.IssueToken(new PipelinePrincipal("u-1", "Admin", "t1", ["admin"], ["orders:write"], clock.GetUtcNow().AddHours(1)));

      for (var i = 0; i < 5; i++)
      {
         var invalid = await dispatcher.SendAsync(
            new TestProtectedCommand(0),
            new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {adminToken}"));

         await Assert.That(invalid.Error.Kind).IsEqualTo(PipelineErrorKind.Validation);
      }

      var ok1 = await dispatcher.SendAsync(
         new TestProtectedCommand(5),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {adminToken}"));

      var ok2 = await dispatcher.SendAsync(
         new TestProtectedCommand(6),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {adminToken}"));

      var limited = await dispatcher.SendAsync(
         new TestProtectedCommand(7),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {adminToken}"));

      await Assert.That(ok1.IsSuccess).IsTrue();
      await Assert.That(ok2.IsSuccess).IsTrue();
      await Assert.That(limited.Error.Kind).IsEqualTo(PipelineErrorKind.RateLimited);
   }

   [Test]
   public async Task MultiTenantUsersWithSameUserIdHaveIsolatedRateLimitsAndCaches()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();

      var tenantAToken = auth.IssueToken(new PipelinePrincipal("same-user", "A", "tenant-a", ["admin"], ["orders:write"], clock.GetUtcNow().AddHours(1)));
      var tenantBToken = auth.IssueToken(new PipelinePrincipal("same-user", "B", "tenant-b", ["admin"], ["orders:write"], clock.GetUtcNow().AddHours(1)));

      await dispatcher.SendAsync(new TestProtectedCommand(1), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {tenantAToken}"));
      await dispatcher.SendAsync(new TestProtectedCommand(2), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {tenantAToken}"));

      var tenantALimited = await dispatcher.SendAsync(new TestProtectedCommand(3), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {tenantAToken}"));
      var tenantBAllowed = await dispatcher.SendAsync(new TestProtectedCommand(3), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {tenantBToken}"));

      await Assert.That(tenantALimited.Error.Kind).IsEqualTo(PipelineErrorKind.RateLimited);
      await Assert.That(tenantBAllowed.IsSuccess).IsTrue();

      var cacheA = await dispatcher.SendAsync(new TestCachedQuery(99), new InMemoryTransportContext().WithCookie("beskar_sid", tenantAToken));
      var cacheB = await dispatcher.SendAsync(new TestCachedQuery(99), new InMemoryTransportContext().WithCookie("beskar_sid", tenantBToken));

      await Assert.That(cacheA.Value).IsNotEqualTo(cacheB.Value);
   }

   [Test]
   public async Task RawPipelineStillHonorsExplicitAuthorizeWhileOmittingCorrelation()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();

      var anon = await dispatcher.SendAsync(new TestRawAuthorizedQuery(), new InMemoryTransportContext());
      await Assert.That(anon.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);

      var adminToken = auth.IssueToken(new PipelinePrincipal("u-raw", "Raw", null, ["admin"], [], clock.GetUtcNow().AddHours(1)));
      var authed = await dispatcher.SendAsync(
         new TestRawAuthorizedQuery(),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {adminToken}"));

      await Assert.That(authed.IsSuccess).IsTrue();
      await Assert.That(authed.Value).IsEqualTo("raw-auth:u-raw:");
   }

   [Test]
   public async Task ConcurrencyBulkheadRejectsOverflowAndAlwaysReleasesSlotAfterException()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var firstTask = dispatcher.SendAsync(
         new TestBlockingCommand(started, release, ThrowOnRelease: true),
         new InMemoryTransportContext()).AsTask();

      await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

      var overflow = await dispatcher.SendAsync(
         new TestBlockingCommand(new TaskCompletionSource(), new TaskCompletionSource()),
         new InMemoryTransportContext());

      await Assert.That(overflow.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(overflow.Error.Code).IsEqualTo("pipeline.concurrency_exceeded");
      await Assert.That(overflow.Error.RetryAfterSeconds).IsEqualTo(1);

      release.TrySetResult();
      var firstResult = await firstTask;

      await Assert.That(firstResult.Error.Kind).IsEqualTo(PipelineErrorKind.Unexpected);

      var nextRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      nextRelease.SetResult();
      var recovered = await dispatcher.SendAsync(
         new TestBlockingCommand(new TaskCompletionSource(), nextRelease),
         new InMemoryTransportContext());

      await Assert.That(recovered.IsSuccess).IsTrue();
   }

   [Test]
   public async Task ConcurrentIdempotencyReturnsConflictAndDoesNotDoubleExecuteHandler()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);

      await using var scope1 = provider.CreateAsyncScope();
      await using var scope2 = provider.CreateAsyncScope();

      var d1 = scope1.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var d2 = scope2.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var inFlight = d1.SendAsync(
         new TestBlockingCommand(started, release),
         new InMemoryTransportContext(remoteAddress: "10.0.0.1").WithMetadata("Idempotency-Key", "race-key-1")).AsTask();

      await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

      var duplicate = await d2.SendAsync(
         new TestBlockingCommand(new TaskCompletionSource(), new TaskCompletionSource()),
         new InMemoryTransportContext(remoteAddress: "10.0.0.1").WithMetadata("Idempotency-Key", "race-key-1"));

      await Assert.That(duplicate.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);

      release.TrySetResult();
      var completed = await inFlight;

      await Assert.That(completed.IsSuccess).IsTrue();

      var replay = await d2.SendAsync(
         new TestBlockingCommand(new TaskCompletionSource(), new TaskCompletionSource()),
         new InMemoryTransportContext(remoteAddress: "10.0.0.1").WithMetadata("Idempotency-Key", "race-key-1"));

      await Assert.That(replay.IsSuccess).IsTrue();
      await Assert.That(replay.Value).IsEqualTo(completed.Value);
   }

   [Test]
   public async Task TimeoutStageCancelsRetryStageBackoffDeterministically()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var handler = scope.ServiceProvider.GetRequiredService<TestTimeoutRetryHandler>();

      var pending = dispatcher.SendAsync(new TestTimeoutRetryCommand(), new InMemoryTransportContext()).AsTask();

      clock.Advance(TimeSpan.FromMilliseconds(60));

      var result = await pending;

      await Assert.That(result.IsFailure).IsTrue();
      await Assert.That(result.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(result.Error.Code).IsEqualTo("pipeline.timeout");
      await Assert.That(handler.Attempts).IsEqualTo(1);
   }

   [Test]
   public async Task ConcurrentIdempotencyWithoutBulkheadReturnsConflictAndAbandonsOnTransientFailure()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);

      await using var scope1 = provider.CreateAsyncScope();
      await using var scope2 = provider.CreateAsyncScope();

      var d1 = scope1.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var d2 = scope2.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var handler1 = scope1.ServiceProvider.GetRequiredService<TestConcurrentIdempotentHandler>();

      var missingKey = await d1.SendAsync(new TestConcurrentIdempotentCommand(), new InMemoryTransportContext());
      await Assert.That(missingKey.Error.Kind).IsEqualTo(PipelineErrorKind.Validation);
      await Assert.That(missingKey.Error.Code).IsEqualTo("idempotency.key_required");

      var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var firstTask = d1.SendAsync(
         new TestConcurrentIdempotentCommand(started, release),
         new InMemoryTransportContext(remoteAddress: "10.0.0.5").WithMetadata("Idempotency-Key", "true-race-key")).AsTask();

      await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

      var inProgress = await d2.SendAsync(
         new TestConcurrentIdempotentCommand(),
         new InMemoryTransportContext(remoteAddress: "10.0.0.5").WithMetadata("Idempotency-Key", "true-race-key"));

      await Assert.That(inProgress.Error.Kind).IsEqualTo(PipelineErrorKind.Conflict);
      await Assert.That(inProgress.Error.Code).IsEqualTo("idempotency.in_progress");

      release.TrySetResult();
      var firstDone = await firstTask;

      await Assert.That(firstDone.IsSuccess).IsTrue();
      await Assert.That(handler1.Calls).IsEqualTo(1);

      var replayTransport = new InMemoryTransportContext(remoteAddress: "10.0.0.5").WithMetadata("Idempotency-Key", "true-race-key");
      var replay = await d2.SendAsync(new TestConcurrentIdempotentCommand(), replayTransport);

      await Assert.That(replay.IsSuccess).IsTrue();
      await Assert.That(replay.Value).IsEqualTo(firstDone.Value);
      await Assert.That(replayTransport.ResponseMetadata["X-Idempotent-Replay"]).IsEqualTo("true");

      var transient1 = await d1.SendAsync(
         new TestConcurrentIdempotentCommand(FailTransient: true),
         new InMemoryTransportContext(remoteAddress: "10.0.0.5").WithMetadata("Idempotency-Key", "transient-key"));
      var transient2 = await d1.SendAsync(
         new TestConcurrentIdempotentCommand(FailTransient: false),
         new InMemoryTransportContext(remoteAddress: "10.0.0.5").WithMetadata("Idempotency-Key", "transient-key"));

      await Assert.That(transient1.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(transient2.IsSuccess).IsTrue();

      var conflict1 = await d1.SendAsync(
         new TestConcurrentIdempotentCommand(FailConflict: true),
         new InMemoryTransportContext(remoteAddress: "10.0.0.5").WithMetadata("Idempotency-Key", "conflict-key"));
      var conflictReplay = await d1.SendAsync(
         new TestConcurrentIdempotentCommand(FailConflict: false),
         new InMemoryTransportContext(remoteAddress: "10.0.0.5").WithMetadata("Idempotency-Key", "conflict-key"));

      await Assert.That(conflict1.Error.Kind).IsEqualTo(PipelineErrorKind.Conflict);
      await Assert.That(conflictReplay.Error.Kind).IsEqualTo(PipelineErrorKind.Conflict);
      await Assert.That(conflictReplay.Error.Code).IsEqualTo("test.conflict");
   }

   [Test]
   public async Task RetryStageExhaustsMaxAttemptsWithExponentialBackoffAndSkipsNonTransientOrThrowing()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);

      await using var s1 = provider.CreateAsyncScope();
      var d1 = s1.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var h1 = s1.ServiceProvider.GetRequiredService<TestRetryExhaustionHandler>();

      var pending = d1.SendAsync(new TestRetryExhaustionCommand("always-unavailable"), new InMemoryTransportContext()).AsTask();
      await Assert.That(h1.Attempts).IsEqualTo(1);
      await Assert.That(pending.IsCompleted).IsFalse();

      clock.Advance(TimeSpan.FromMilliseconds(49));
      await Assert.That(h1.Attempts).IsEqualTo(1);

      clock.Advance(TimeSpan.FromMilliseconds(1));
      await Assert.That(h1.Attempts).IsEqualTo(2);
      await Assert.That(pending.IsCompleted).IsFalse();

      clock.Advance(TimeSpan.FromMilliseconds(100));
      var exhausted = await pending;

      await Assert.That(exhausted.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(exhausted.Error.Message).IsEqualTo("attempt-3");
      await Assert.That(h1.Attempts).IsEqualTo(3);

      await using var s2 = provider.CreateAsyncScope();
      var d2 = s2.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var h2 = s2.ServiceProvider.GetRequiredService<TestRetryExhaustionHandler>();

      var val = await d2.SendAsync(new TestRetryExhaustionCommand("validation"), new InMemoryTransportContext());
      await Assert.That(val.Error.Kind).IsEqualTo(PipelineErrorKind.Validation);
      await Assert.That(h2.Attempts).IsEqualTo(1);

      await using var s3 = provider.CreateAsyncScope();
      var d3 = s3.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var h3 = s3.ServiceProvider.GetRequiredService<TestRetryExhaustionHandler>();

      var thrown = await d3.SendAsync(new TestRetryExhaustionCommand("throw"), new InMemoryTransportContext());
      await Assert.That(thrown.Error.Kind).IsEqualTo(PipelineErrorKind.Unexpected);
      await Assert.That(h3.Attempts).IsEqualTo(1);
   }

   [Test]
   public async Task IdempotencyPayloadFingerprintDetectsMismatchForValidatedAndKeyableCommands()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);
      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var first = await dispatcher.SendAsync(
         new TestValidatedIdempotentCommand("SKU-1", 2),
         new InMemoryTransportContext(remoteAddress: "10.0.0.1").WithMetadata("Idempotency-Key", "fp-key-1"));
      var samePayload = await dispatcher.SendAsync(
         new TestValidatedIdempotentCommand("SKU-1", 2),
         new InMemoryTransportContext(remoteAddress: "10.0.0.1").WithMetadata("Idempotency-Key", "fp-key-1"));
      var differentPayload = await dispatcher.SendAsync(
         new TestValidatedIdempotentCommand("SKU-1", 99),
         new InMemoryTransportContext(remoteAddress: "10.0.0.1").WithMetadata("Idempotency-Key", "fp-key-1"));

      await Assert.That(first.IsSuccess).IsTrue();
      await Assert.That(samePayload.IsSuccess).IsTrue();
      await Assert.That(samePayload.Value).IsEqualTo("SKU-1:2");
      await Assert.That(differentPayload.Error.Kind).IsEqualTo(PipelineErrorKind.Conflict);
      await Assert.That(differentPayload.Error.Code).IsEqualTo("idempotency.payload_mismatch");

      var keyableFirst = await dispatcher.SendAsync(
         new TestKeyableIdempotentCommand("acct-1", 10m),
         new InMemoryTransportContext(remoteAddress: "10.0.0.1").WithMetadata("Idempotency-Key", "fp-key-2"));
      var keyableMismatch = await dispatcher.SendAsync(
         new TestKeyableIdempotentCommand("acct-1", 500m),
         new InMemoryTransportContext(remoteAddress: "10.0.0.1").WithMetadata("Idempotency-Key", "fp-key-2"));

      await Assert.That(keyableFirst.IsSuccess).IsTrue();
      await Assert.That(keyableMismatch.Error.Kind).IsEqualTo(PipelineErrorKind.Conflict);
      await Assert.That(keyableMismatch.Error.Code).IsEqualTo("idempotency.payload_mismatch");
   }

   [Test]
   public async Task RetryStageSkipsBulkheadRejectionsAndAppliesBoundedJitter()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);

      await using var s1 = provider.CreateAsyncScope();
      await using var s2 = provider.CreateAsyncScope();
      var d1 = s1.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var d2 = s2.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var held = d1.SendAsync(new TestRetryBulkheadCommand(started, release), new InMemoryTransportContext()).AsTask();
      await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

      var rejected = await d2.SendAsync(new TestRetryBulkheadCommand(), new InMemoryTransportContext());

      await Assert.That(rejected.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(rejected.Error.Code).IsEqualTo("pipeline.concurrency_exceeded");

      release.TrySetResult();
      await held;

      var jitterStage = new RetryStage<TestRetryExhaustionCommand, PipelineResult<int>>(
         clock,
         jitterProvider: static maxExclusive => maxExclusive - 1);

      var ctx = new PipelineContext();
      ctx.Initialize(new InMemoryTransportContext(), 0);
      ctx.RetryPolicy = new RetryPolicy(2, 100);

      var handler = new TestRetryExhaustionHandler();
      var next = new CommandHandlerInvoker<TestRetryExhaustionCommand, PipelineResult<int>>(handler);

      var pending = jitterStage.ExecuteAsync(new TestRetryExhaustionCommand("always-unavailable"), ctx, next, CancellationToken.None).AsTask();
      await Assert.That(handler.Attempts).IsEqualTo(1);

      clock.Advance(TimeSpan.FromMilliseconds(124));
      await Assert.That(handler.Attempts).IsEqualTo(1);

      clock.Advance(TimeSpan.FromMilliseconds(1));
      var done = await pending;

      await Assert.That(done.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(handler.Attempts).IsEqualTo(2);
   }

   [Test]
   public async Task ExcludedPipelinesOmitsStageOnPublicPipelineAndRunsOnDefaultPipeline()
   {
      var clock = new ManualTimeProvider();
      var trace = new StageTraceLog();
      await using var provider = BuildProvider(clock, trace);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var pub = await dispatcher.SendAsync(new TestPublicPipelineQuery("hi"), new InMemoryTransportContext());
      await Assert.That(pub.IsSuccess).IsTrue();
      await Assert.That(trace.Events.Contains("non-public-stage")).IsFalse();

      var def = await dispatcher.SendAsync(new TestAnonymousCommand("yo"), new InMemoryTransportContext());
      await Assert.That(def.IsSuccess).IsTrue();
      await Assert.That(trace.Events.Contains("non-public-stage")).IsTrue();
   }

   [Test]
   public async Task InvalidBearerHeaderDoesNotSilentlyFallBackToValidSessionCookie()
   {
      var clock = new ManualTimeProvider();
      await using var provider = BuildProvider(clock);
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var validToken = auth.IssueToken(new PipelinePrincipal("u-sec", "Sec", "t1", ["admin"], ["orders:write"], clock.GetUtcNow().AddHours(1)));

      var poisoned = new InMemoryTransportContext()
         .WithMetadata("Authorization", "Bearer invalid.token")
         .WithCookie("beskar_sid", validToken);

      var rejected = await dispatcher.SendAsync(new TestProtectedCommand(5), poisoned);
      await Assert.That(rejected.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
      await Assert.That(rejected.Error.Code).IsEqualTo("auth.invalid_token");

      var cookieOnly = new InMemoryTransportContext().WithCookie("beskar_sid", validToken);
      var allowed = await dispatcher.SendAsync(new TestProtectedCommand(5), cookieOnly);
      await Assert.That(allowed.IsSuccess).IsTrue();
   }

   private static ServiceProvider BuildProvider(ManualTimeProvider clock, StageTraceLog? trace = null)
   {
      var services = new ServiceCollection();

      if (trace is not null)
      {
         services.AddSingleton(trace);
      }

      services
         .AddBeskarPipelines()
         .UseTimeProvider(clock)
         .UseHmacAuthentication(o => o.SecretKey = "stage-combo-signing-secret-32b!!")
         .UseLocalization(o => o.SupportedLanguages = ["en", "de", "es"])
         .AddGeneratedPipelineHandlers();

      return services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });
   }
}
