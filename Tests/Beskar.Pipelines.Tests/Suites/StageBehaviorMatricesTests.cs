using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Caching;
using Beskar.Pipelines.Concurrency;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Dispatch;
using Beskar.Pipelines.Idempotency;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.RateLimiting;
using Beskar.Pipelines.Stages;
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class StageBehaviorMatricesTests
{
   [Test]
   [MatrixDataSource]
   public async Task AuthorizationStageTokenExtractionAndRoleScopeMatrix(
      [Matrix("bearer", "cookie", "fallback", "missing", "invalid-bearer-with-cookie")] string source,
      [Matrix(true, false)] bool hasRole,
      [Matrix(true, false)] bool hasScope)
   {
      var clock = new ManualTimeProvider();
      var options = new HmacAuthOptions
      {
         SecretKey = "auth-stage-matrix-secret-32byte!",
         CookieName = "beskar_sid",
         FallbackTokenMetadataKey = "X-Session-Token"
      };

      using var authenticator = new HmacSessionAuthenticator(options, clock);
      var localizer = new DictionaryPipelineLocalizer();
      var stage = new AuthorizationStage<TestProtectedCommand, PipelineResult<int>>(authenticator, options, localizer);

      string[] roles = hasRole ? ["admin"] : ["viewer"];
      string[] scopes = hasScope ? ["orders:write"] : ["orders:read"];
      var validToken = authenticator.IssueToken(new PipelinePrincipal("u-1", "User", "t-1", roles, scopes, clock.GetUtcNow().AddHours(1)));

      var transport = new InMemoryTransportContext();

      switch (source)
      {
         case "bearer":
            transport.WithMetadata("Authorization", $"Bearer {validToken}");
            break;

         case "cookie":
            transport.WithCookie("beskar_sid", validToken);
            break;

         case "fallback":
            transport.WithMetadata("X-Session-Token", validToken);
            break;

         case "invalid-bearer-with-cookie":
            transport.WithMetadata("Authorization", "Bearer bad.token");
            transport.WithCookie("beskar_sid", validToken);
            break;
      }

      var ctx = new PipelineContext();
      ctx.Initialize(transport, 0);
      ctx.AuthorizationRequirement = new AuthorizationRequirement(["admin"], ["orders:write"]);

      var handler = new TestProtectedHandler();
      var next = new CommandHandlerInvoker<TestProtectedCommand, PipelineResult<int>>(handler);

      var res = await stage.ExecuteAsync(new TestProtectedCommand(5), ctx, next, CancellationToken.None);

      if (source is "missing" or "invalid-bearer-with-cookie")
      {
         await Assert.That(res.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
      }
      else if (!hasRole || !hasScope)
      {
         await Assert.That(res.Error.Kind).IsEqualTo(PipelineErrorKind.Forbidden);
      }
      else
      {
         await Assert.That(res.IsSuccess).IsTrue();
      }
   }

   [Test]
   [MatrixDataSource]
   public async Task ResponseCacheStageVaryByLanguageAndPrincipalMatrix(
      [Matrix(true, false)] bool varyByLanguage,
      [Matrix(true, false)] bool varyByPrincipal,
      [Matrix(true, false)] bool changeLanguageOnSecondCall,
      [Matrix(true, false)] bool changePrincipalOnSecondCall)
   {
      var clock = new ManualTimeProvider();
      var cache = new InMemoryResponseCache(clock);
      var stage = new ResponseCacheStage<TestCachedQuery, PipelineResult<string>>(cache);
      var handler = new TestCachedHandler();
      var next = new QueryHandlerInvoker<TestCachedQuery, PipelineResult<string>>(handler);

      var policy = new ResponseCachePolicy("cache-matrix", 60, varyByLanguage, varyByPrincipal);

      var t1 = new InMemoryTransportContext();
      var ctx1 = new PipelineContext();
      ctx1.Initialize(t1, 0);
      ctx1.Language = "en";
      ctx1.Principal = new PipelinePrincipal("u-1", "A", "t-1", [], [], clock.GetUtcNow().AddHours(1));
      ctx1.ResponseCachePolicy = policy;

      var r1 = await stage.ExecuteAsync(new TestCachedQuery(10), ctx1, next, CancellationToken.None);

      var t2 = new InMemoryTransportContext();
      var ctx2 = new PipelineContext();
      ctx2.Initialize(t2, 0);
      ctx2.Language = changeLanguageOnSecondCall ? "de" : "en";
      ctx2.Principal = changePrincipalOnSecondCall
         ? new PipelinePrincipal("u-2", "B", "t-1", [], [], clock.GetUtcNow().AddHours(1))
         : ctx1.Principal;
      ctx2.ResponseCachePolicy = policy;

      var r2 = await stage.ExecuteAsync(new TestCachedQuery(10), ctx2, next, CancellationToken.None);

      var expectHit = (!varyByLanguage || !changeLanguageOnSecondCall)
         && (!varyByPrincipal || !changePrincipalOnSecondCall);

      await Assert.That(t1.ResponseMetadata["X-Cache"]).IsEqualTo("MISS");
      await Assert.That(t2.ResponseMetadata["X-Cache"]).IsEqualTo(expectHit ? "HIT" : "MISS");
      await Assert.That(r1.Value == r2.Value).IsEqualTo(expectHit);
   }

   [Test]
   [MatrixDataSource]
   public async Task IdempotencyStageRequireKeyAndOwnerIsolationMatrix(
      [Matrix(true, false)] bool requireKey,
      [Matrix(true, false)] bool sendKey,
      [Matrix(true, false)] bool sameOwnerOnSecondCall)
   {
      var clock = new ManualTimeProvider();
      var store = new InMemoryIdempotencyStore(clock);
      var stage = new IdempotencyStage<TestIdempotentCommand, PipelineResult<int>>(store, new DictionaryPipelineLocalizer());
      var handler = new TestIdempotentHandler();
      var next = new CommandHandlerInvoker<TestIdempotentCommand, PipelineResult<int>>(handler);
      var policy = new IdempotencyPolicy("idem-matrix", 60, requireKey);

      var t1 = new InMemoryTransportContext(remoteAddress: "10.0.0.1");

      if (sendKey)
      {
         t1.WithMetadata("Idempotency-Key", "k-1");
      }

      var ctx1 = new PipelineContext();
      ctx1.Initialize(t1, 0);
      ctx1.IdempotencyPolicy = policy;

      var r1 = await stage.ExecuteAsync(new TestIdempotentCommand(false), ctx1, next, CancellationToken.None);

      if (requireKey && !sendKey)
      {
         await Assert.That(r1.Error.Kind).IsEqualTo(PipelineErrorKind.Validation);
         await Assert.That(r1.Error.Code).IsEqualTo("idempotency.key_required");
         return;
      }

      await Assert.That(r1.IsSuccess).IsTrue();

      var t2 = new InMemoryTransportContext(remoteAddress: sameOwnerOnSecondCall ? "10.0.0.1" : "10.0.0.2");

      if (sendKey)
      {
         t2.WithMetadata("Idempotency-Key", "k-1");
      }

      var ctx2 = new PipelineContext();
      ctx2.Initialize(t2, 0);
      ctx2.IdempotencyPolicy = policy;

      var r2 = await stage.ExecuteAsync(new TestIdempotentCommand(false), ctx2, next, CancellationToken.None);

      var expectReplay = sendKey && sameOwnerOnSecondCall;
      await Assert.That(r2.IsSuccess).IsTrue();
      await Assert.That(r2.Value == r1.Value).IsEqualTo(expectReplay);
      await Assert.That(t2.ResponseMetadata.ContainsKey("X-Idempotent-Replay")).IsEqualTo(expectReplay);
   }

   [Test]
   [MatrixDataSource]
   public async Task RateLimitStagePartitionByPrincipalVsRemoteAddressMatrix(
      [Matrix(true, false)] bool partitionByPrincipal,
      [Matrix(true, false)] bool authenticated,
      [Matrix(true, false)] bool sameIp,
      [Matrix(true, false)] bool samePrincipal)
   {
      var clock = new ManualTimeProvider();
      var limiter = new FixedWindowRateLimiter(clock);
      var stage = new RateLimitStage<TestProtectedCommand, PipelineResult<int>>(limiter, new DictionaryPipelineLocalizer());
      var handler = new TestProtectedHandler();
      var next = new CommandHandlerInvoker<TestProtectedCommand, PipelineResult<int>>(handler);
      var policy = new RateLimitPolicy("rl-matrix", 1, 60, partitionByPrincipal);

      var t1 = new InMemoryTransportContext(remoteAddress: "10.1.1.1");
      var ctx1 = new PipelineContext();
      ctx1.Initialize(t1, 0);
      ctx1.RateLimitPolicy = policy;

      if (authenticated)
      {
         ctx1.Principal = new PipelinePrincipal("u-1", "A", "t-1", [], [], clock.GetUtcNow().AddHours(1));
      }

      var r1 = await stage.ExecuteAsync(new TestProtectedCommand(1), ctx1, next, CancellationToken.None);
      await Assert.That(r1.IsSuccess).IsTrue();

      var t2 = new InMemoryTransportContext(remoteAddress: sameIp ? "10.1.1.1" : "10.1.1.2");
      var ctx2 = new PipelineContext();
      ctx2.Initialize(t2, 0);
      ctx2.RateLimitPolicy = policy;

      if (authenticated)
      {
         var secondUser = samePrincipal ? "u-1" : "u-2";
         ctx2.Principal = new PipelinePrincipal(secondUser, "B", "t-1", [], [], clock.GetUtcNow().AddHours(1));
      }

      var r2 = await stage.ExecuteAsync(new TestProtectedCommand(2), ctx2, next, CancellationToken.None);
      var expectLimited = (partitionByPrincipal && authenticated) ? samePrincipal : sameIp;

      if (expectLimited)
      {
         await Assert.That(r2.Error.Kind).IsEqualTo(PipelineErrorKind.RateLimited);
         await Assert.That(t2.ResponseMetadata.ContainsKey("Retry-After")).IsTrue();
      }
      else
      {
         await Assert.That(r2.IsSuccess).IsTrue();
      }
   }

   [Test]
   public async Task ConditionalStagesPassThroughCleanlyWhenPolicyIsNull()
   {
      var clock = new ManualTimeProvider();
      var localizer = new DictionaryPipelineLocalizer();
      var ctx = new PipelineContext();
      ctx.Initialize(new InMemoryTransportContext(), 0);

      var cmdHandler = new TestProtectedHandler();
      var cmdNext = new CommandHandlerInvoker<TestProtectedCommand, PipelineResult<int>>(cmdHandler);

      var rl = new RateLimitStage<TestProtectedCommand, PipelineResult<int>>(new FixedWindowRateLimiter(clock), localizer);
      var idem = new IdempotencyStage<TestProtectedCommand, PipelineResult<int>>(new InMemoryIdempotencyStore(clock), localizer);
      var conc = new ConcurrencyLimitStage<TestProtectedCommand, PipelineResult<int>>(new InMemoryConcurrencyLimiter(), localizer);
      var timeout = new TimeoutStage<TestProtectedCommand, PipelineResult<int>>(clock, localizer);
      var cache = new ResponseCacheStage<TestCachedQuery, PipelineResult<string>>(new InMemoryResponseCache(clock));

      await Assert.That((await rl.ExecuteAsync(new TestProtectedCommand(1), ctx, cmdNext, CancellationToken.None)).IsSuccess).IsTrue();
      await Assert.That((await idem.ExecuteAsync(new TestProtectedCommand(2), ctx, cmdNext, CancellationToken.None)).IsSuccess).IsTrue();
      await Assert.That((await conc.ExecuteAsync(new TestProtectedCommand(3), ctx, cmdNext, CancellationToken.None)).IsSuccess).IsTrue();
      await Assert.That((await timeout.ExecuteAsync(new TestProtectedCommand(4), ctx, cmdNext, CancellationToken.None)).IsSuccess).IsTrue();

      var qNext = new QueryHandlerInvoker<TestCachedQuery, PipelineResult<string>>(new TestCachedHandler());
      await Assert.That((await cache.ExecuteAsync(new TestCachedQuery(5), ctx, qNext, CancellationToken.None)).IsSuccess).IsTrue();
   }

   [Test]
   public async Task IdempotencyStagePreventsCrossUserDelimiterInjectionAndRejectsInvalidKeys()
   {
      var clock = new ManualTimeProvider();
      var store = new InMemoryIdempotencyStore(clock);
      var stage = new IdempotencyStage<TestIdempotentCommand, PipelineResult<int>>(store, new DictionaryPipelineLocalizer());
      var handler = new TestIdempotentHandler();
      var next = new CommandHandlerInvoker<TestIdempotentCommand, PipelineResult<int>>(handler);
      var policy = new IdempotencyPolicy("global::Sample.CreateOrder", 60, requireKey: true);

      var victimTransport = new InMemoryTransportContext().WithMetadata("Idempotency-Key", "order-1");
      var victimCtx = new PipelineContext();
      victimCtx.Initialize(victimTransport, 0);
      victimCtx.Principal = new PipelinePrincipal("bob", "Bob", "acme", [], [], clock.GetUtcNow().AddHours(1));
      victimCtx.IdempotencyPolicy = policy;

      var victimResult = await stage.ExecuteAsync(new TestIdempotentCommand(false), victimCtx, next, CancellationToken.None);

      var attackerTransport = new InMemoryTransportContext().WithMetadata("Idempotency-Key", "bob:order-1");
      var attackerCtx = new PipelineContext();
      attackerCtx.Initialize(attackerTransport, 0);
      attackerCtx.Principal = new PipelinePrincipal("acme", "Attacker", null, [], [], clock.GetUtcNow().AddHours(1));
      attackerCtx.IdempotencyPolicy = policy;

      var attackerResult = await stage.ExecuteAsync(new TestIdempotentCommand(false), attackerCtx, next, CancellationToken.None);

      await Assert.That(victimResult.IsSuccess).IsTrue();
      await Assert.That(attackerResult.IsSuccess).IsTrue();
      await Assert.That(attackerResult.Value).IsNotEqualTo(victimResult.Value);
      await Assert.That(attackerTransport.ResponseMetadata.ContainsKey("X-Idempotent-Replay")).IsFalse();

      string[] invalidKeys =
      [
         new string('a', IdempotencyStage<TestIdempotentCommand, PipelineResult<int>>.MaxKeyLength + 1),
         "bad\r\nkey",
         "bad key",
         "bad\u00e9key"
      ];

      for (var i = 0; i < invalidKeys.Length; i++)
      {
         var badTransport = new InMemoryTransportContext().WithMetadata("Idempotency-Key", invalidKeys[i]);
         var badCtx = new PipelineContext();
         badCtx.Initialize(badTransport, 0);
         badCtx.IdempotencyPolicy = policy;

         var badResult = await stage.ExecuteAsync(new TestIdempotentCommand(false), badCtx, next, CancellationToken.None);

         await Assert.That(badResult.IsFailure).IsTrue();
         await Assert.That(badResult.Error.Kind).IsEqualTo(PipelineErrorKind.Validation);
         await Assert.That(badResult.Error.Code).IsEqualTo("idempotency.invalid_key");
      }
   }

   [Test]
   public async Task ResponseCacheStagePreventsAnonAndDelimiterPrincipalCollisions()
   {
      var clock = new ManualTimeProvider();
      var cache = new InMemoryResponseCache(clock);
      var stage = new ResponseCacheStage<TestCachedQuery, PipelineResult<string>>(cache);
      var handler = new TestCachedHandler();
      var next = new QueryHandlerInvoker<TestCachedQuery, PipelineResult<string>>(handler);
      var policy = new ResponseCachePolicy("global::Sample.GetProfile", 60, varyByLanguage: true, varyByPrincipal: true);

      var anonTransport = new InMemoryTransportContext();
      var anonCtx = new PipelineContext();
      anonCtx.Initialize(anonTransport, 0);
      anonCtx.Language = "en";
      anonCtx.ResponseCachePolicy = policy;

      var rAnon = await stage.ExecuteAsync(new TestCachedQuery(42), anonCtx, next, CancellationToken.None);

      var namedAnonTransport = new InMemoryTransportContext();
      var namedAnonCtx = new PipelineContext();
      namedAnonCtx.Initialize(namedAnonTransport, 0);
      namedAnonCtx.Language = "en";
      namedAnonCtx.Principal = new PipelinePrincipal("anon", "Anon User", null, [], [], clock.GetUtcNow().AddHours(1));
      namedAnonCtx.ResponseCachePolicy = policy;

      var rNamedAnon = await stage.ExecuteAsync(new TestCachedQuery(42), namedAnonCtx, next, CancellationToken.None);

      var pipeTenantA = new InMemoryTransportContext();
      var ctxA = new PipelineContext();
      ctxA.Initialize(pipeTenantA, 0);
      ctxA.Language = "en";
      ctxA.Principal = new PipelinePrincipal("b:c", "A", "a", [], [], clock.GetUtcNow().AddHours(1));
      ctxA.ResponseCachePolicy = policy;

      var rA = await stage.ExecuteAsync(new TestCachedQuery(42), ctxA, next, CancellationToken.None);

      var pipeTenantB = new InMemoryTransportContext();
      var ctxB = new PipelineContext();
      ctxB.Initialize(pipeTenantB, 0);
      ctxB.Language = "en";
      ctxB.Principal = new PipelinePrincipal("c", "B", "a:b", [], [], clock.GetUtcNow().AddHours(1));
      ctxB.ResponseCachePolicy = policy;

      var rB = await stage.ExecuteAsync(new TestCachedQuery(42), ctxB, next, CancellationToken.None);

      await Assert.That(anonTransport.ResponseMetadata["X-Cache"]).IsEqualTo("MISS");
      await Assert.That(namedAnonTransport.ResponseMetadata["X-Cache"]).IsEqualTo("MISS");
      await Assert.That(pipeTenantA.ResponseMetadata["X-Cache"]).IsEqualTo("MISS");
      await Assert.That(pipeTenantB.ResponseMetadata["X-Cache"]).IsEqualTo("MISS");
      await Assert.That(rNamedAnon.Value).IsNotEqualTo(rAnon.Value);
      await Assert.That(rB.Value).IsNotEqualTo(rA.Value);
   }
}
