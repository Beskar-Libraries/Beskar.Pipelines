using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Caching;
using Beskar.Pipelines.Concurrency;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Dispatch;
using Beskar.Pipelines.Idempotency;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.Observability;
using Beskar.Pipelines.RateLimiting;
using Beskar.Pipelines.Stages;
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class CoreHardeningAndBugFixTests
{
   [Test]
   public async Task PipelineResultToStringFormatsOkFailAndDefaultWithoutThrowing()
   {
      var ok = PipelineResult<int>.Ok(42);
      var okNull = PipelineResult<string?>.Ok(null);
      var fail = PipelineResult<int>.Fail(PipelineError.Validation("v.code", "Invalid input."));
      PipelineResult<int> defaultResult = default;

      var okText = ok.ToString();
      var okNullText = okNull.ToString();
      var failText = fail.ToString();
      var defaultText = defaultResult.ToString();

      await Assert.That(okText).Contains("IsSuccess = True");
      await Assert.That(okText).Contains("Value = 42");
      await Assert.That(okNullText).Contains("IsSuccess = True");
      await Assert.That(failText).Contains("IsSuccess = False");
      await Assert.That(failText).Contains("v.code");
      await Assert.That(defaultText).Contains("IsSuccess = False");
   }

   [Test]
   public async Task CookieSpecDefaultHasHardenedSecurityFlagsAndPreservesExplicitOverrides()
   {
      CookieSpec defaultSpec = default;
      var newSpec = new CookieSpec();
      var overridden = defaultSpec with
      {
         Path = "/api",
         HttpOnly = false,
         Secure = false,
         SameSite = CookieSameSite.Strict,
         Domain = "example.com",
         MaxAge = TimeSpan.FromMinutes(15)
      };

      await Assert.That(defaultSpec).IsEqualTo(newSpec);
      await Assert.That(defaultSpec.Path).IsEqualTo("/");
      await Assert.That(defaultSpec.HttpOnly).IsTrue();
      await Assert.That(defaultSpec.Secure).IsTrue();
      await Assert.That(defaultSpec.SameSite).IsEqualTo(CookieSameSite.Lax);
      await Assert.That(defaultSpec.MaxAge).IsNull();
      await Assert.That(defaultSpec.Domain).IsNull();

      await Assert.That(overridden.Path).IsEqualTo("/api");
      await Assert.That(overridden.HttpOnly).IsFalse();
      await Assert.That(overridden.Secure).IsFalse();
      await Assert.That(overridden.SameSite).IsEqualTo(CookieSameSite.Strict);
      await Assert.That(overridden.Domain).IsEqualTo("example.com");
      await Assert.That(overridden.MaxAge).IsEqualTo(TimeSpan.FromMinutes(15));

      var header = RawHttpCookieFormatter.FormatSetCookie("sid", "tok-1", default);

      await Assert.That(header).Contains("Path=/");
      await Assert.That(header).Contains("; Secure");
      await Assert.That(header).Contains("; HttpOnly");
      await Assert.That(header).Contains("; SameSite=Lax");
   }

   [Test]
   public async Task FormFilePartRejectsNegativeLength()
   {
      await Assert.That(() => new FormFilePart("file", "a.bin", "application/octet-stream", -1, static () => Stream.Null))
         .Throws<ArgumentOutOfRangeException>();
   }

   [Test]
   public async Task PipelinePrincipalRejectsNullUserIdAndNormalizesNullDisplayName()
   {
      var expires = new DateTimeOffset(2026, 6, 15, 13, 0, 0, TimeSpan.Zero);

      await Assert.That(() => new PipelinePrincipal(null!, "Name", null, [], [], expires))
         .Throws<ArgumentNullException>();

      var principal = new PipelinePrincipal("user-1", null!, null, [], [], expires);

      await Assert.That(principal.UserId).IsEqualTo("user-1");
      await Assert.That(principal.DisplayName).IsEqualTo(string.Empty);
   }

   [Test]
   public async Task InMemoryResponseCacheRetrievesCachedNullHonorsSubSecondTicksAndSaturatesLargeTtl()
   {
      var clock = new ManualTimeProvider();
      var cache = new InMemoryResponseCache(clock);

      cache.Set<string?>("null-key", null, TimeSpan.FromMilliseconds(500));

      clock.Advance(TimeSpan.FromMilliseconds(250));
      var foundNull = cache.TryGet<string?>("null-key", out var cachedNull);
      var wrongValueType = cache.TryGet<int>("null-key", out var wrongInt);

      await Assert.That(foundNull).IsTrue();
      await Assert.That(cachedNull).IsNull();
      await Assert.That(wrongValueType).IsFalse();
      await Assert.That(wrongInt).IsEqualTo(0);

      clock.Advance(TimeSpan.FromMilliseconds(250));
      var expiredNull = cache.TryGet<string?>("null-key", out _);

      await Assert.That(expiredNull).IsFalse();

      cache.Set("max-key", "value", TimeSpan.MaxValue);
      await Assert.That(cache.TryGet<string>("max-key", out var maxVal)).IsTrue();
      await Assert.That(maxVal).IsEqualTo("value");

      cache.Set("max-key", "value", TimeSpan.Zero);
      await Assert.That(cache.TryGet<string>("max-key", out _)).IsFalse();
   }

   [Test]
   public async Task FixedWindowRateLimiterHandlesBackwardClockJumpWithoutInflatingRetryAfter()
   {
      var clock = new ManualTimeProvider();
      var limiter = new FixedWindowRateLimiter(clock, maxTrackedKeys: 64);

      await Assert.That(limiter.TryAcquire("api", "u1", 1, 60, out _, out _)).IsTrue();
      await Assert.That(limiter.TryAcquire("api", "u1", 1, 60, out _, out var retryBefore)).IsFalse();
      await Assert.That(retryBefore).IsEqualTo(60);

      clock.Advance(TimeSpan.FromSeconds(-120));

      var allowedAfterBackJump = limiter.TryAcquire("api", "u1", 1, 60, out var remaining, out _);
      var deniedSecond = limiter.TryAcquire("api", "u1", 1, 60, out _, out var retryAfterBackJump);

      await Assert.That(allowedAfterBackJump).IsTrue();
      await Assert.That(remaining).IsEqualTo(0);
      await Assert.That(deniedSecond).IsFalse();
      await Assert.That(retryAfterBackJump).IsGreaterThanOrEqualTo(1);
      await Assert.That(retryAfterBackJump).IsLessThanOrEqualTo(60);
   }

   [Test]
   public async Task InMemoryConcurrencyLimiterPrunesIdleBucketsAndPreservesActiveOnes()
   {
      var limiter = new InMemoryConcurrencyLimiter(maxBuckets: 64);

      await Assert.That(limiter.TryEnter("active-bucket", 1)).IsTrue();

      for (var i = 0; i < 64; i++)
      {
         var bucket = $"idle-{i}";
         await Assert.That(limiter.TryEnter(bucket, 1)).IsTrue();
         limiter.Exit(bucket);
      }

      await Assert.That(limiter.TryEnter("trigger-prune", 1)).IsTrue();
      await Assert.That(limiter.TrackedBuckets).IsLessThan(64);
      await Assert.That(limiter.TryEnter("active-bucket", 1)).IsFalse();

      limiter.Exit("active-bucket");
      limiter.Exit("trigger-prune");

      await Assert.That(limiter.TryEnter("active-bucket", 1)).IsTrue();
      limiter.Exit("active-bucket");
   }

   [Test]
   public async Task MetricsStageRecordsRequestOnSynchronousThrow()
   {
      var clock = new ManualTimeProvider();
      using var metrics = new PipelineMetrics();
      var stage = new MetricsStage<TestPingQuery, PipelineResult<string>>(clock, metrics);
      var context = new PipelineContext();
      context.Initialize(new InMemoryTransportContext(), clock.GetTimestamp());

      var next = new DelegatePipelineNext<TestPingQuery, PipelineResult<string>>(
         (_, _, _) =>
         {
            clock.Advance(TimeSpan.FromMilliseconds(5));
            throw new InvalidOperationException("Sync boom.");
         });

      await Assert.That(async () => await stage.ExecuteAsync(new TestPingQuery(1), context, next, CancellationToken.None))
         .Throws<InvalidOperationException>();

      await Assert.That(metrics.CaptureSnapshot().TotalRequests).IsEqualTo(1L);
   }

   [Test]
   public async Task ExceptionHandlingStageShieldsThrowingExceptionObserver()
   {
      using var metrics = new PipelineMetrics();
      var observer = new ThrowingExceptionObserver();
      var stage = new ExceptionHandlingStage<TestPingQuery, PipelineResult<string>>(
         new DictionaryPipelineLocalizer(),
         metrics,
         observer);

      var context = new PipelineContext();
      context.Initialize(new InMemoryTransportContext(), 0);
      context.RequestName = nameof(TestPingQuery);

      var next = new DelegatePipelineNext<TestPingQuery, PipelineResult<string>>(
         static (_, _, _) => throw new InvalidOperationException("Handler boom."));

      var result = await stage.ExecuteAsync(new TestPingQuery(1), context, next, CancellationToken.None);

      await Assert.That(result.IsFailure).IsTrue();
      await Assert.That(result.Error.Kind).IsEqualTo(PipelineErrorKind.Unexpected);
      await Assert.That(observer.Calls).IsEqualTo(1);
      await Assert.That(metrics.CaptureSnapshot().UnhandledExceptions).IsEqualTo(1L);
   }

   [Test]
   public async Task RetryStageRunsInsideRateLimitClampsLargeDelayAndShortCircuitsSingleAttempt()
   {
      var clock = new ManualTimeProvider();
      var services = new ServiceCollection();
      services.AddSingleton<TimeProvider>(clock);
      services
         .AddBeskarPipelines()
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var handler = scope.ServiceProvider.GetRequiredService<TestRetryRateLimitHandler>();
      var transport = new InMemoryTransportContext(remoteAddress: "10.1.2.3");

      var result = await dispatcher.SendAsync(new TestRetryRateLimitCommand(FailCount: 1), transport);

      await Assert.That(result.IsSuccess).IsTrue();
      await Assert.That(result.Value).IsEqualTo(2);
      await Assert.That(handler.Calls).IsEqualTo(2);
      await Assert.That(transport.ResponseMetadata["X-RateLimit-Remaining"]).IsEqualTo("0");

      var singleAttemptStage = new RetryStage<TestPingQuery, PipelineResult<string>>(clock);
      var singleCtx = new PipelineContext();
      singleCtx.Initialize(new InMemoryTransportContext(), 0);
      singleCtx.RetryPolicy = new RetryPolicy(1, 50, 0);

      var calls = 0;
      var unavailableNext = new DelegatePipelineNext<TestPingQuery, PipelineResult<string>>(
         (_, _, _) =>
         {
            calls++;
            return ValueTask.FromResult(PipelineResult<string>.Fail(PipelineError.Unavailable("u", "down")));
         });

      var singleResult = await singleAttemptStage.ExecuteAsync(new TestPingQuery(1), singleCtx, unavailableNext, CancellationToken.None);

      await Assert.That(singleResult.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(calls).IsEqualTo(1);

      var clampedCtx = new PipelineContext();
      clampedCtx.Initialize(new InMemoryTransportContext(), 0);
      clampedCtx.RetryPolicy = new RetryPolicy(2, int.MaxValue, 0);

      calls = 0;
      var pending = singleAttemptStage.ExecuteAsync(new TestPingQuery(2), clampedCtx, unavailableNext, CancellationToken.None).AsTask();

      await Assert.That(calls).IsEqualTo(1);

      clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromMilliseconds(1));
      await Assert.That(calls).IsEqualTo(1);

      clock.Advance(TimeSpan.FromMilliseconds(1));
      var clampedResult = await pending;

      await Assert.That(clampedResult.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(calls).IsEqualTo(2);
   }

   [Test]
   public async Task IdempotencyStageAbandonsRateLimitedResponses()
   {
      var clock = new ManualTimeProvider();
      var store = new InMemoryIdempotencyStore(clock);
      var stage = new IdempotencyStage<TestIdempotentCommand, PipelineResult<int>>(store, new DictionaryPipelineLocalizer());

      var attempts = 0;
      var next = new DelegatePipelineNext<TestIdempotentCommand, PipelineResult<int>>(
         (_, _, _) =>
         {
            attempts++;

            if (attempts == 1)
            {
               return ValueTask.FromResult(PipelineResult<int>.Fail(PipelineError.RateLimited("rl", "Slow down.", 5)));
            }

            return ValueTask.FromResult(PipelineResult<int>.Ok(99));
         });

      var ctx1 = new PipelineContext();
      ctx1.Initialize(new InMemoryTransportContext().WithMetadata("Idempotency-Key", "rl-abandon-key"), 0);
      ctx1.IdempotencyPolicy = new IdempotencyPolicy("scope", 60, requireKey: true);

      var first = await stage.ExecuteAsync(new TestIdempotentCommand(false), ctx1, next, CancellationToken.None);

      var ctx2 = new PipelineContext();
      ctx2.Initialize(new InMemoryTransportContext().WithMetadata("Idempotency-Key", "rl-abandon-key"), 0);
      ctx2.IdempotencyPolicy = new IdempotencyPolicy("scope", 60, requireKey: true);

      var second = await stage.ExecuteAsync(new TestIdempotentCommand(false), ctx2, next, CancellationToken.None);

      await Assert.That(first.Error.Kind).IsEqualTo(PipelineErrorKind.RateLimited);
      await Assert.That(second.IsSuccess).IsTrue();
      await Assert.That(second.Value).IsEqualTo(99);
      await Assert.That(attempts).IsEqualTo(2);
   }

   [Test]
   public async Task PipelineEventDispatchParallelAwaitsStartedTasksWhenLaterInvokerThrowsSynchronously()
   {
      var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var firstFinished = false;

      var invoker1 = new DelegateEventInvoker<TestDomainEvent>(async (_, _, _, _) =>
      {
         started.TrySetResult();
         await release.Task.ConfigureAwait(false);
         firstFinished = true;
      });

      var invoker2 = new DelegateEventInvoker<TestDomainEvent>((_, _, _, _) =>
         throw new InvalidOperationException("Sync invoker failure."));

      var dispatch = new PipelineEventDispatch<TestDomainEvent>([invoker1, invoker2]);
      var context = new PipelineContext();
      context.Initialize(new InMemoryTransportContext(), 0);
      using var services = new ServiceCollection().BuildServiceProvider();

      var publishTask = dispatch.PublishParallelAsync(new TestDomainEvent(1), context, services, null, CancellationToken.None).AsTask();
      await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

      await Assert.That(publishTask.IsCompleted).IsFalse();

      release.TrySetResult();

      await Assert.That(async () => await publishTask).Throws<InvalidOperationException>();
      await Assert.That(firstFinished).IsTrue();

      var faultedRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var failingInvoker1 = new DelegateEventInvoker<TestDomainEvent>(async (_, _, _, _) =>
      {
         await faultedRelease.Task.ConfigureAwait(false);
      });

      var dispatchMulti = new PipelineEventDispatch<TestDomainEvent>([failingInvoker1, invoker2]);
      var multiTask = dispatchMulti.PublishParallelAsync(new TestDomainEvent(2), context, services, null, CancellationToken.None).AsTask();
      faultedRelease.TrySetException(new ArgumentException("Async failure."));

      AggregateException? captured = null;

      try
      {
         await multiTask;
      }
      catch (AggregateException agg)
      {
         captured = agg;
      }

      await Assert.That(captured).IsNotNull();
      await Assert.That(captured!.InnerExceptions.Count).IsEqualTo(2);
   }

   [Test]
   public async Task DictionaryPipelineLocalizerHandlesRegionalSubtagFallbackNullKeyAndEnglishFallback()
   {
      var custom = new Dictionary<string, IReadOnlyDictionary<string, string>>
      {
         ["zh-Hans"] = new Dictionary<string, string> { ["greeting"] = "你好" },
         ["fr"] = new Dictionary<string, string> { ["greeting"] = "Bonjour" }
      };

      var localizer = new DictionaryPipelineLocalizer("fr-CA", custom);

      await Assert.That(localizer.GetString("de-DE", "auth.unauthorized")).IsEqualTo("Authentifizierung erforderlich.");
      await Assert.That(localizer.GetString("zh-Hans-CN", "greeting")).IsEqualTo("你好");
      await Assert.That(localizer.GetString("ja-JP", "greeting")).IsEqualTo("Bonjour");
      await Assert.That(localizer.GetString("ja-JP", "auth.unauthorized")).IsEqualTo("Authentication is required.");
      await Assert.That(localizer.GetString("en", null!)).IsEqualTo(string.Empty);
      await Assert.That(localizer.GetString("en", string.Empty)).IsEqualTo(string.Empty);
   }

   [Test]
   public async Task AcceptLanguageParserMatchesMultiSubtagRightToLeftPerRfc4647()
   {
      string[] supported = ["en", "zh-Hans", "zh"];

      await Assert.That(AcceptLanguageParser.MatchSupported("zh-Hans-CN".AsSpan(), supported)).IsEqualTo("zh-Hans");
      await Assert.That(AcceptLanguageParser.MatchSupported("zh-Hant-TW".AsSpan(), supported)).IsEqualTo("zh");
      await Assert.That(AcceptLanguageParser.Negotiate("zh-Hans-CN;q=0.9, en;q=0.5".AsSpan(), supported)).IsEqualTo("zh-Hans");
   }

   [Test]
   public async Task ClearSessionTokenResetsPrincipalToAnonymousAndRevokesToken()
   {
      var clock = new ManualTimeProvider();
      var options = new HmacAuthOptions();
      var revocations = new InMemoryTokenRevocationStore(clock);
      var transport = new InMemoryTransportContext();
      var context = new PipelineContext();
      context.Initialize(transport, 0);
      context.Principal = new PipelinePrincipal("u-42", "Alice", "t-1", ["user"], [], clock.GetUtcNow().AddHours(1), "jti-42");

      context.ClearSessionToken(options, revocations);

      await Assert.That(context.IsAuthenticated).IsFalse();
      await Assert.That(context.Principal).IsEqualTo(PipelinePrincipal.Anonymous);
      await Assert.That(revocations.IsRevoked("jti-42")).IsTrue();
      await Assert.That(transport.DeletedCookies.Count).IsEqualTo(1);
   }

   [Test]
   public async Task RawHttpTransportContextRejectsHeaderInjectionAndCookieFormatterUnquotesValues()
   {
      var raw = new RawHttpTransportContext();

      await Assert.That(() => raw.SetResponseMetadata("X-Bad\r\nName", "ok")).Throws<ArgumentException>();
      await Assert.That(() => raw.SetResponseMetadata("X-Header", "ok\r\nX-Injected: 1")).Throws<ArgumentException>();
      await Assert.That(() => raw.SetResponseMetadata("X-Header", "ok\0null")).Throws<ArgumentException>();
      await Assert.That(() => raw.SetContentType("text/plain\r\nEvil: 1")).Throws<ArgumentException>();

      raw.SetResponseMetadata("X-Header", "safe\tvalue 123");
      raw.SetContentType("application/json; charset=utf-8");

      await Assert.That(raw.ResponseHeaders["X-Header"]).IsEqualTo("safe\tvalue 123");
      await Assert.That(raw.ResponseContentType).IsEqualTo("application/json; charset=utf-8");

      var found = RawHttpCookieFormatter.TryFindCookie("other=1; beskar_sid=\"tok-abc\"; tail=2".AsSpan(), "beskar_sid".AsSpan(), out var cookieVal);

      await Assert.That(found).IsTrue();
      await Assert.That(cookieVal).IsEqualTo("tok-abc");
   }

   [Test]
   public async Task InMemoryAndWebSocketTransportsHonorCancellationOnPushAsync()
   {
      using var cts = new CancellationTokenSource();
      cts.Cancel();

      var memory = new InMemoryTransportContext();
      var callbackInvoked = false;
      var ws = new WebSocketTransportContext(
         pushCallback: (_, _, _) =>
         {
            callbackInvoked = true;
            return ValueTask.CompletedTask;
         },
         recordPushedFrames: true);

      byte[] payload = [1, 2];
      var memoryTask = memory.PushAsync("evt", payload, cts.Token);
      var wsTask = ws.PushAsync("evt", payload, cts.Token);

      await Assert.That(memoryTask.IsCanceled).IsTrue();
      await Assert.That(wsTask.IsCanceled).IsTrue();
      await Assert.That(memory.PushedFrames.Count).IsEqualTo(0);
      await Assert.That(ws.PushedFrames.Count).IsEqualTo(0);
      await Assert.That(callbackInvoked).IsFalse();
   }

   [Test]
   public async Task VerifiedTokenCacheUpdatesExistingKeyWithoutEvictionAndEvictsPartiallyOnOverflow()
   {
      var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
      var cache = new VerifiedTokenCache(maxEntries: 16);
      var p1 = new PipelinePrincipal("u1", "One", null, [], [], now.AddHours(1), "j1");
      var p2 = new PipelinePrincipal("u2", "Two", null, [], [], now.AddHours(1), "j2");

      var sameShardKeys = new List<string>(20);
      var targetShard = string.GetHashCode("seed-0".AsSpan(), StringComparison.Ordinal) & 15;

      for (var i = 0; sameShardKeys.Count < 17; i++)
      {
         var candidate = $"seed-{i}";

         if ((string.GetHashCode(candidate.AsSpan(), StringComparison.Ordinal) & 15) == targetShard)
         {
            sameShardKeys.Add(candidate);
         }
      }

      for (var i = 0; i < 16; i++)
      {
         cache.Set(sameShardKeys[i].AsSpan(), p1, now);
      }

      cache.Set(sameShardKeys[0].AsSpan(), p2, now);

      var retainedAfterUpdate = 0;

      for (var i = 0; i < 16; i++)
      {
         if (cache.TryGet(sameShardKeys[i].AsSpan(), out _))
         {
            retainedAfterUpdate++;
         }
      }

      await Assert.That(retainedAfterUpdate).IsEqualTo(16);
      await Assert.That(cache.TryGet(sameShardKeys[0].AsSpan(), out var updated)).IsTrue();
      await Assert.That(updated!.UserId).IsEqualTo("u2");

      cache.Set(sameShardKeys[16].AsSpan(), p1, now);

      var retainedAfterOverflow = 0;

      for (var i = 0; i < 17; i++)
      {
         if (cache.TryGet(sameShardKeys[i].AsSpan(), out _))
         {
            retainedAfterOverflow++;
         }
      }

      await Assert.That(retainedAfterOverflow).IsEqualTo(13);
   }

   [Test]
   public async Task PipelineMetricsInitializesMeterWithExpectedNameAndVersion()
   {
      using var metrics = new PipelineMetrics();

      await Assert.That(metrics.Meter.Name).IsEqualTo(PipelineMetrics.MeterName);
      await Assert.That(metrics.Meter.Version).IsEqualTo("1.0.0");
   }
}
