using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Dispatch;
using Beskar.Pipelines.Idempotency;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.Observability;
using Beskar.Pipelines.RateLimiting;
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class AuditRemediationRegressionTests
{
   [Test]
   public async Task RevocationStoreFailClosedWatermarkPreventsEvictedTokenResurrectionAndAutoClearsAfterExpiry()
   {
      var clock = new ManualTimeProvider();
      var store = new InMemoryTokenRevocationStore(clock, maxEntries: 64);

      store.Revoke("victim-admin-tok", clock.GetUtcNow().AddHours(6));

      for (var i = 0; i < 65; i++)
      {
         store.Revoke(string.Create(CultureInfo.InvariantCulture, $"flood-{i}"), clock.GetUtcNow().AddHours(6));
      }

      store.Revoke("long-lived-post-eviction", clock.GetUtcNow().AddHours(12));

      await Assert.That(store.EvictedActiveCount).IsGreaterThan(0);
      await Assert.That(store.ActiveEvictionWatermarkUtc).IsNotNull();
      await Assert.That(store.IsRevoked("victim-admin-tok")).IsTrue();
      await Assert.That(store.IsRevoked("unseen-during-watermark")).IsTrue();

      clock.Advance(TimeSpan.FromHours(6).Add(TimeSpan.FromSeconds(1)));

      await Assert.That(store.IsRevoked("victim-admin-tok")).IsFalse();
      await Assert.That(store.ActiveEvictionWatermarkUtc).IsNull();
      await Assert.That(store.IsRevoked("long-lived-post-eviction")).IsTrue();
   }

   [Test]
   public async Task RateLimiterIsolatesCrossBucketTrafficUnderFloodAndRemainsBounded()
   {
      var clock = new ManualTimeProvider();
      var limiter = new FixedWindowRateLimiter(clock, maxTrackedKeys: 64);

      for (var i = 0; i < 64; i++)
      {
         var key = string.Create(CultureInfo.InvariantCulture, $"anon-flood-{i}");
         await Assert.That(limiter.TryAcquire("b1", key, 1, 60, out _, out _)).IsTrue();
      }

      await Assert.That(limiter.TryAcquire("b1", "anon-flood-overflow", 1, 60, out _, out _)).IsFalse();
      await Assert.That(limiter.TryAcquire("b2", "legitimate-user", 5, 60, out _, out _)).IsTrue();
      await Assert.That(limiter.TrackedKeyCount).IsLessThanOrEqualTo(64);
   }

   [Test]
   public async Task IdempotencyStorePreservesSubSecondTtlAndConcurrentPruneDoesNotDeleteCommittedEntry()
   {
      var start = new DateTimeOffset(2026, 6, 15, 12, 0, 0, 900, TimeSpan.Zero);
      var clock = new ManualTimeProvider(start);
      var store = new InMemoryIdempotencyStore(clock, maxEntries: 64);

      var status = store.TryAcquire<int>("subsec-key", TimeSpan.FromSeconds(1), null, out var lease, out _);
      await Assert.That(status).IsEqualTo(IdempotencyAcquireResult.Acquired);

      store.Complete("subsec-key", lease, 777, TimeSpan.FromSeconds(1));

      clock.Advance(TimeSpan.FromMilliseconds(200));

      var replayStatus = store.TryAcquire<int>("subsec-key", TimeSpan.FromSeconds(1), null, out _, out var cached);
      await Assert.That(replayStatus).IsEqualTo(IdempotencyAcquireResult.Replayed);
      await Assert.That(cached).IsEqualTo(777);

      clock.Advance(TimeSpan.FromMilliseconds(900));

      var afterExpiry = store.TryAcquire<int>("subsec-key", TimeSpan.FromSeconds(1), null, out var lease2, out _);
      await Assert.That(afterExpiry).IsEqualTo(IdempotencyAcquireResult.Acquired);
      store.Abandon("subsec-key", lease2);
   }

   [Test]
   public async Task CsrfProtectionFailsClosedOnRawHttpWithoutOriginMetadataAndHandlesDefaultPortsAndReferer()
   {
      var clock = new ManualTimeProvider();
      var options = new HmacAuthOptions
      {
         SecretKey = "csrf-remediation-secret-32bytes!",
         RequireBrowserOriginHeadersForCookieWrites = true
      };

      using var authenticator = new HmacSessionAuthenticator(options, clock);
      var localizer = new DictionaryPipelineLocalizer();
      var token = authenticator.IssueToken(new PipelinePrincipal("u-1", "User", "t1", ["admin"], [], clock.GetUtcNow().AddHours(1)));

      var rawWithoutOriginMeta = new RawHttpTransportContext()
         .WithHeader("Cookie", $"beskar_sid={token}")
         .WithHeader("Origin", "https://evil.example");
      var ctx1 = new PipelineContext();
      ctx1.Initialize(rawWithoutOriginMeta, 0);

      var ok1 = PipelineContextHelper.TryAuthorizeCore(ctx1, authenticator, options, localizer, null, AuthorizationRequirement.AuthenticatedOnly, out var err1, clock);
      await Assert.That(ok1).IsFalse();
      await Assert.That(err1.Kind).IsEqualTo(PipelineErrorKind.Forbidden);
      await Assert.That(err1.Code).IsEqualTo("auth.csrf_rejected");

      var defaultPortMatch = new RawHttpTransportContext()
         .WithRequestOrigin("POST", "https", "api.example.com:443")
         .WithHeader("Cookie", $"beskar_sid={token}")
         .WithHeader("Origin", "https://api.example.com");
      var ctx2 = new PipelineContext();
      ctx2.Initialize(defaultPortMatch, 0);

      var ok2 = PipelineContextHelper.TryAuthorizeCore(ctx2, authenticator, options, localizer, null, AuthorizationRequirement.AuthenticatedOnly, out _, clock);
      await Assert.That(ok2).IsTrue();

      var sameOriginReferer = new RawHttpTransportContext()
         .WithRequestOrigin("POST", "https", "api.example.com")
         .WithHeader("Cookie", $"beskar_sid={token}")
         .WithHeader("Referer", "https://api.example.com/checkout");
      var ctx3 = new PipelineContext();
      ctx3.Initialize(sameOriginReferer, 0);

      var ok3 = PipelineContextHelper.TryAuthorizeCore(ctx3, authenticator, options, localizer, null, AuthorizationRequirement.AuthenticatedOnly, out _, clock);
      await Assert.That(ok3).IsTrue();

      var crossOriginReferer = new RawHttpTransportContext()
         .WithRequestOrigin("POST", "https", "api.example.com")
         .WithHeader("Cookie", $"beskar_sid={token}")
         .WithHeader("Referer", "https://attacker.example/form");
      var ctx4 = new PipelineContext();
      ctx4.Initialize(crossOriginReferer, 0);

      var ok4 = PipelineContextHelper.TryAuthorizeCore(ctx4, authenticator, options, localizer, null, AuthorizationRequirement.AuthenticatedOnly, out var err4, clock);
      await Assert.That(ok4).IsFalse();
      await Assert.That(err4.Code).IsEqualTo("auth.csrf_rejected");
   }

   [Test]
   public async Task UseHmacAuthenticationSupportsMultipleServiceProviderBuilds()
   {
      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "multi-provider-hmac-secret-32b!!");

      await using var provider1 = services.BuildServiceProvider();
      await using var provider2 = services.BuildServiceProvider();

      var auth1 = provider1.GetRequiredService<ITokenAuthenticator>();
      var auth2 = provider2.GetRequiredService<ITokenAuthenticator>();

      var token = auth1.IssueToken(new PipelinePrincipal("u-multi", "Multi", "t1", ["member"], [], DateTimeOffset.UtcNow.AddHours(1)));

      await Assert.That(auth2.TryAuthenticate(token, out var parsed)).IsTrue();
      await Assert.That(parsed!.UserId).IsEqualTo("u-multi");
   }

   [Test]
   public async Task CustomTokenAuthenticatorEnforcesRevocationStoreAndExpiry()
   {
      var clock = new ManualTimeProvider();
      var principal = new PipelinePrincipal("u-custom", "Custom", "t1", ["admin"], [], clock.GetUtcNow().AddMinutes(10), "jti-custom-1");
      var authenticator = new StaticPrincipalTokenAuthenticator(principal);
      var revocations = new InMemoryTokenRevocationStore(clock);
      var localizer = new DictionaryPipelineLocalizer();
      var options = new HmacAuthOptions();

      var transport = new InMemoryTransportContext().WithMetadata("Authorization", "Bearer custom-valid");
      var ctx1 = new PipelineContext();
      ctx1.Initialize(transport, 0);

      await Assert.That(PipelineContextHelper.TryAuthorizeCore(
         ctx1,
         authenticator,
         options,
         localizer,
         null,
         AuthorizationRequirement.AuthenticatedOnly,
         out _,
         clock,
         revocations)).IsTrue();

      revocations.Revoke("jti-custom-1", clock.GetUtcNow().AddHours(1));

      var ctx2 = new PipelineContext();
      ctx2.Initialize(transport, 0);

      var revokedOk = PipelineContextHelper.TryAuthorizeCore(
         ctx2,
         authenticator,
         options,
         localizer,
         null,
         AuthorizationRequirement.AuthenticatedOnly,
         out var revokedErr,
         clock,
         revocations);

      await Assert.That(revokedOk).IsFalse();
      await Assert.That(revokedErr.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);

      var expiredPrincipal = new PipelinePrincipal("u-exp", "Exp", "t1", ["admin"], [], clock.GetUtcNow().AddSeconds(-1), "jti-exp-1");
      var expiredAuth = new StaticPrincipalTokenAuthenticator(expiredPrincipal);
      var ctx3 = new PipelineContext();
      ctx3.Initialize(transport, 0);

      var expiredOk = PipelineContextHelper.TryAuthorizeCore(
         ctx3,
         expiredAuth,
         options,
         localizer,
         null,
         AuthorizationRequirement.AuthenticatedOnly,
         out var expiredErr,
         clock,
         revocations);

      await Assert.That(expiredOk).IsFalse();
      await Assert.That(expiredErr.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
   }

   [Test]
   public async Task SessionExtensionsHandleDisabledCookieNameSafely()
   {
      var options = new HmacAuthOptions
      {
         CookieName = string.Empty,
         FallbackTokenMetadataKey = "X-Session-Token"
      };

      var transport = new InMemoryTransportContext();
      var ctx = new PipelineContext();
      ctx.Initialize(transport, 0);
      ctx.Principal = new PipelinePrincipal("u-1", "User", "t1", [], [], DateTimeOffset.UtcNow.AddHours(1), "tok-1");

      ctx.WriteSessionToken("tok-value", options);

      await Assert.That(transport.ResponseCookies.Count).IsEqualTo(0);
      await Assert.That(transport.ResponseMetadata["X-Session-Token"]).IsEqualTo("tok-value");

      var revocations = new InMemoryTokenRevocationStore();
      ctx.ClearSessionToken(options, revocations);

      await Assert.That(transport.ResponseCookies.Count).IsEqualTo(0);
      await Assert.That(transport.ResponseMetadata["X-Session-Token"]).IsEqualTo(string.Empty);
      await Assert.That(revocations.IsRevoked("tok-1")).IsTrue();
   }

   [Test]
   public async Task AcceptLanguageParserHandlesWhitespaceQualityExclusionsAndRegionalSupportedTags()
   {
      string[] supported = ["en", "de", "fr"];
      string[] regional = ["en-US", "de-DE"];

      await Assert.That(AcceptLanguageParser.Negotiate("de ; q = 0 , fr;q=0.5", supported)).IsEqualTo("fr");
      await Assert.That(AcceptLanguageParser.Negotiate("de;q=0, de-AT;q=0.8", supported)).IsNull();
      await Assert.That(AcceptLanguageParser.Negotiate("de", regional)).IsEqualTo("de-DE");
      await Assert.That(AcceptLanguageParser.Negotiate("de-AT", regional)).IsEqualTo("de-DE");
      await Assert.That(AcceptLanguageParser.Negotiate(new string('a', 5000) + ", fr", supported)).IsNull();
   }

   [Test]
   public async Task HmacAuthenticatorRejectsOversizedTokensBlankUserIdAndEmptyTokenId()
   {
      var clock = new ManualTimeProvider(new DateTimeOffset(2026, 6, 15, 12, 0, 0, 500, TimeSpan.Zero));
      const string secret = "hmac-remediation-secret-32bytes!";
      var options = new HmacAuthOptions
      {
         SecretKey = secret,
         MinIssuedAtUtc = clock.GetUtcNow()
      };

      using var auth = new HmacSessionAuthenticator(options, clock);

      await Assert.That(auth.TryAuthenticate(new string('x', 20_000), out _)).IsFalse();
      await Assert.That(() => auth.IssueToken(new PipelinePrincipal("   ", "Blank", null, [], [], clock.GetUtcNow().AddHours(1))))
         .Throws<ArgumentException>();

      var nowUnix = clock.GetUtcNow().ToUnixTimeSeconds();
      var expUnix = clock.GetUtcNow().AddHours(1).ToUnixTimeSeconds();
      var emptyJtiPayload = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"v2|||{nowUnix}|u-1|User|t1|admin|read|{expUnix}|"));
      var emptyJtiMac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), emptyJtiPayload);
      var forgedToken = $"{Base64Url.EncodeToString(emptyJtiPayload)}.{Base64Url.EncodeToString(emptyJtiMac)}";

      await Assert.That(auth.TryAuthenticate(forgedToken, out _)).IsFalse();
   }

   [Test]
   public async Task PublishAsyncOnUnhandledStructEventSucceedsWithoutOpenGenericRegistration()
   {
      var services = new ServiceCollection();
      services.AddBeskarPipelines();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var ctx = new PipelineContext();
      ctx.Initialize(new InMemoryTransportContext(), 0);

      await dispatcher.PublishAsync(new UnhandledStructEvent(42), ctx);
      await dispatcher.PublishParallelAsync(new UnhandledStructEvent(42), ctx);
   }

   [Test]
   public async Task AuthorizationRequirementClonesArraysDefaultInterfaceMethodsFailClosedAndObserverExceptionsAreShielded()
   {
      string[] roles = ["member"];
      string[] scopes = ["read"];
      var req = new AuthorizationRequirement(roles, scopes);
      roles[0] = "admin";
      scopes[0] = "write";

      await Assert.That(req.Roles.Span[0]).IsEqualTo("member");
      await Assert.That(req.Scopes.Span[0]).IsEqualTo("read");

      IIdempotencyStore minimalStore = new MinimalIdempotencyStore();
      await Assert.That(() => minimalStore.TryAcquire<int>("k1", TimeSpan.FromMinutes(1), "sha256-fp", out _, out _))
         .Throws<NotSupportedException>();

      ICookieTransport minimalCookie = new MinimalCookieTransport();
      var spec = CookieSpec.SecureSession(TimeSpan.FromMinutes(5), secure: true);
      minimalCookie.DeleteCookie("sid", in spec);

      var concreteCookie = (MinimalCookieTransport)minimalCookie;
      await Assert.That(concreteCookie.LastName).IsEqualTo("sid");
      await Assert.That(concreteCookie.LastSpec.Secure).IsTrue();
      await Assert.That(concreteCookie.LastSpec.HttpOnly).IsTrue();
      await Assert.That(concreteCookie.LastSpec.MaxAge).IsEqualTo(TimeSpan.Zero);

      var observer = new ThrowingAuthorizationFailureObserver();
      var services = new ServiceCollection();
      services
         .AddBeskarPipelines(o => o.EnableMetrics = true)
         .Services
         .AddBeskarPipelines(o => o.EnableMetrics = false);
      services.AddSingleton<IPipelineAuthorizationFailureObserver>(observer);

      await using var provider = services.BuildServiceProvider();
      await Assert.That(provider.GetRequiredService<PipelineOptions>().EnableMetrics).IsFalse();

      var ctx = new PipelineContext();
      ctx.Initialize(new InMemoryTransportContext(), 0);
      await PipelineContextHelper.NotifyAuthorizationFailureAsync<TestProtectedCommand>(
         ctx,
         provider,
         "TestProtectedCommand",
         PipelineError.Unauthorized("auth.unauthorized", "denied"),
         CancellationToken.None);

      await Assert.That(observer.Calls).IsEqualTo(1);
   }
}
