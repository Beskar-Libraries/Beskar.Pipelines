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
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class HmacSecurityAndAdversarialTests
{
   [Test]
   public async Task DelimiterAndPercentInjectionInPrincipalFieldsCannotForgeRolesOrClaims()
   {
      var clock = new ManualTimeProvider();
      using var auth = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = "adversarial-secret-key-32-bytes!!" },
         clock);

      var original = new PipelinePrincipal(
         userId: "bob|admin|%7C%25",
         displayName: "Bob | %25, Admin",
         tenantId: "tenant|x%2C",
         roles: ["member,admin", "tier|gold%25"],
         scopes: ["read,write", "scope|1%7C"],
         expiresAtUtc: clock.GetUtcNow().AddHours(1),
         tokenId: "tok|99%25");

      var token = auth.IssueToken(original);
      var ok = auth.TryAuthenticate(token, out var resolved);

      await Assert.That(ok).IsTrue();
      await Assert.That(resolved!.UserId).IsEqualTo("bob|admin|%7C%25");
      await Assert.That(resolved.DisplayName).IsEqualTo("Bob | %25, Admin");
      await Assert.That(resolved.TenantId).IsEqualTo("tenant|x%2C");
      await Assert.That(resolved.TokenId).IsEqualTo("tok|99%25");
      await Assert.That(resolved.HasRole("admin")).IsFalse();
      await Assert.That(resolved.HasRole("member,admin")).IsTrue();
      await Assert.That(resolved.HasRole("tier|gold%25")).IsTrue();
      await Assert.That(resolved.HasAllScopes(["read,write", "scope|1%7C"])).IsTrue();
      await Assert.That(resolved.HasAllScopes(["write"])).IsFalse();
   }

   [Test]
   public async Task MalformedTokenFuzzMatrixAlwaysFailsClosedWithoutThrowing()
   {
      var clock = new ManualTimeProvider();
      using var auth = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = "fuzz-signing-secret-key-32-bytes!" },
         clock);

      string[] malformed =
      [
         "",
         "   ",
         ".",
         "nodotatall",
         "a.b.c",
         ".onlymac",
         "onlypayload.",
         "!!!.###",
         "YWJj.AAAA",
         new string('A', 6000) + "." + new string('B', 43),
         "YWJj." + new string('B', 200)
      ];

      for (var i = 0; i < malformed.Length; i++)
      {
         var ok = auth.TryAuthenticate(malformed[i], out var principal);

         await Assert.That(ok).IsFalse();
         await Assert.That(principal).IsNull();
      }
   }

   [Test]
   public async Task SignedTokenWithOutOfRangeTimestampEmptyUserOrMissingSegmentsIsRejected()
   {
      var clock = new ManualTimeProvider();
      const string secret = "signed-malformed-secret-32-bytes!";
      using var auth = new HmacSessionAuthenticator(new HmacAuthOptions { SecretKey = secret }, clock);

      var keyBytes = Encoding.UTF8.GetBytes(secret);
      var futureUnix = clock.GetUtcNow().AddHours(1).ToUnixTimeSeconds();

      string[] craftedPayloads =
      [
         string.Create(CultureInfo.InvariantCulture, $"|Name|t|r|s|{futureUnix}|tok"),
         string.Create(CultureInfo.InvariantCulture, $"u1|Name|t|r|s|9999999999999999|tok"),
         string.Create(CultureInfo.InvariantCulture, $"u1|Name|t|r|s|-9999999999999999|tok"),
         string.Create(CultureInfo.InvariantCulture, $"u1|Name|t|r|s|notanumber|tok"),
         string.Create(CultureInfo.InvariantCulture, $"u1|Name|t|r|{futureUnix}"),
         string.Create(CultureInfo.InvariantCulture, $"u1|Name|t|r|s|{futureUnix}|tok|extra")
      ];

      for (var i = 0; i < craftedPayloads.Length; i++)
      {
         var payloadBytes = Encoding.UTF8.GetBytes(craftedPayloads[i]);
         var mac = HMACSHA256.HashData(keyBytes, payloadBytes);
         var forged = $"{Base64Url.EncodeToString(payloadBytes)}.{Base64Url.EncodeToString(mac)}";

         await Assert.That(auth.TryAuthenticate(forged, out _)).IsFalse();
      }
   }

   [Test]
   public async Task ExactExpirationBoundaryRejectsTokenAndOversizedPrincipalThrowsOnIssue()
   {
      var clock = new ManualTimeProvider();
      using var auth = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = "boundary-secret-key-32-bytes!!!!" },
         clock);

      var exp = clock.GetUtcNow().AddSeconds(30);
      var token = auth.IssueToken(new PipelinePrincipal("u1", "A", null, [], [], exp));

      clock.Advance(TimeSpan.FromSeconds(29));
      await Assert.That(auth.TryAuthenticate(token, out _)).IsTrue();

      clock.Advance(TimeSpan.FromSeconds(1));
      await Assert.That(auth.TryAuthenticate(token, out _)).IsFalse();

      var hugePrincipal = new PipelinePrincipal("u1", new string('X', 5000), null, [], [], clock.GetUtcNow().AddHours(1));
      await Assert.That(() => auth.IssueToken(hugePrincipal)).Throws<ArgumentException>();
   }

   [Test]
   public async Task MultiKeyRotationAndDisposedIssueTokenBehaveCorrectly()
   {
      var clock = new ManualTimeProvider();
      const string k1 = "key-version-1-32-bytes-secret!!!";
      const string k2 = "key-version-2-32-bytes-secret!!!";
      const string k3 = "key-version-3-32-bytes-secret!!!";

      using var a1 = new HmacSessionAuthenticator(new HmacAuthOptions { SecretKey = k1 }, clock);
      using var a2 = new HmacSessionAuthenticator(new HmacAuthOptions { SecretKey = k2 }, clock);
      var a3 = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = k3, PreviousSecretKeys = ["", "   ", k2, k1] },
         clock);

      var t1 = a1.IssueToken(new PipelinePrincipal("u1", "One", null, [], [], clock.GetUtcNow().AddHours(1)));
      var t2 = a2.IssueToken(new PipelinePrincipal("u2", "Two", null, [], [], clock.GetUtcNow().AddHours(1)));
      var t3 = a3.IssueToken(new PipelinePrincipal("u3", "Three", null, [], [], clock.GetUtcNow().AddHours(1)));

      await Assert.That(a3.TryAuthenticate(t1, out var p1) && p1!.UserId == "u1").IsTrue();
      await Assert.That(a3.TryAuthenticate(t2, out var p2) && p2!.UserId == "u2").IsTrue();
      await Assert.That(a3.TryAuthenticate(t3, out var p3) && p3!.UserId == "u3").IsTrue();

      a3.Dispose();

      await Assert.That(() => a3.IssueToken(p3!)).Throws<ObjectDisposedException>();
      await Assert.That(a3.TryAuthenticate(t3, out _)).IsFalse();
   }

   [Test]
   public async Task PrincipalRoleMatchingIsCaseInsensitiveAndScopeMatchingIsCaseSensitive()
   {
      var p = new PipelinePrincipal("u1", "Din", null, ["Admin"], ["Orders:Write"], DateTimeOffset.UtcNow.AddHours(1));

      await Assert.That(p.PartitionKey).IsEqualTo("u:2:u1");
      await Assert.That(p.HasRole("admin")).IsTrue();
      await Assert.That(p.HasRole("ADMIN")).IsTrue();
      await Assert.That(p.HasAnyRole(["guest", "admin"])).IsTrue();
      await Assert.That(p.HasAnyRole([])).IsTrue();
      await Assert.That(p.HasAllScopes(["Orders:Write"])).IsTrue();
      await Assert.That(p.HasAllScopes(["orders:write"])).IsFalse();
      await Assert.That(p.HasAllScopes([])).IsTrue();
   }

   [Test]
   public async Task ConcurrentAuthenticationAndRevocationStayConsistent()
   {
      var clock = new ManualTimeProvider();
      var revocations = new InMemoryTokenRevocationStore(clock, pruneThreshold: 64);
      using var auth = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = "concurrent-auth-secret-32-bytes!", EnableVerifiedTokenCache = true },
         clock,
         revocations);

      var exp = clock.GetUtcNow().AddHours(1);
      var tokens = Enumerable.Range(0, 32)
         .Select(i => auth.IssueToken(new PipelinePrincipal(
            string.Create(CultureInfo.InvariantCulture, $"u-{i}"),
            "User",
            "t1",
            ["member"],
            [],
            exp,
            string.Create(CultureInfo.InvariantCulture, $"jti-{i}"))))
         .ToArray();

      await Parallel.ForEachAsync(Enumerable.Range(0, 32), async (i, ct) =>
      {
         await Task.Yield();
         var okBefore = auth.TryAuthenticate(tokens[i], out _);

         if (!okBefore)
         {
            throw new InvalidOperationException("Expected valid authentication before revocation.");
         }

         if (i % 2 == 0)
         {
            revocations.Revoke(string.Create(CultureInfo.InvariantCulture, $"jti-{i}"), exp);
         }
      });

      for (var i = 0; i < 32; i++)
      {
         var valid = auth.TryAuthenticate(tokens[i], out _);

         if (i % 2 == 0)
         {
            await Assert.That(valid).IsFalse();
         }
         else
         {
            await Assert.That(valid).IsTrue();
         }
      }
   }

   [Test]
   public async Task RawHttpCookieFormatterBlocksCrlfNullAndDelimiterInjection()
   {
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("bad\r\nname", "val", default)).Throws<ArgumentException>();
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("bad;name", "val", default)).Throws<ArgumentException>();
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("bad=name", "val", default)).Throws<ArgumentException>();
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("sid", "val\r\nSet-Cookie: evil=1", default)).Throws<ArgumentException>();
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("sid", "val; HttpOnly", default)).Throws<ArgumentException>();
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("sid", "val\0x", default)).Throws<ArgumentException>();
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("sid", "ok", new CookieSpec { Path = "/a\r\nb" })).Throws<ArgumentException>();
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("sid", "ok", new CookieSpec { Domain = "a.com;bad" })).Throws<ArgumentException>();
      await Assert.That(() => RawHttpCookieFormatter.FormatDeleteCookie("bad name")).Throws<ArgumentException>();
      await Assert.That(() => RawHttpCookieFormatter.FormatDeleteCookie("sid", "/\n")).Throws<ArgumentException>();
   }

   [Test]
   public async Task CorrelationHelperRejectsControlCharsAndOversizedIncomingHeaders()
   {
      string[] unsafeIds =
      [
         "",
         "   ",
         "abc\r\nX-Evil: 1",
         "abc\ndef",
         "abc\0def",
         "abc\u007Fdef",
         new string('a', 129)
      ];

      for (var i = 0; i < unsafeIds.Length; i++)
      {
         var transport = new InMemoryTransportContext().WithMetadata("X-Correlation-Id", unsafeIds[i]);
         var ctx = new PipelineContext();
         ctx.Initialize(transport, 0);

         PipelineContextHelper.ApplyCorrelation(ctx);

         await Assert.That(ctx.CorrelationId).IsNotEqualTo(unsafeIds[i]);
         await Assert.That(ctx.CorrelationId.Length).IsEqualTo(16);
         await Assert.That(transport.ResponseMetadata["X-Correlation-Id"]).IsEqualTo(ctx.CorrelationId);
      }

      var validTransport = new InMemoryTransportContext().WithMetadata("X-Correlation-Id", "  req-12345  ");
      var validCtx = new PipelineContext();
      validCtx.Initialize(validTransport, 0);

      PipelineContextHelper.ApplyCorrelation(validCtx);

      await Assert.That(validCtx.CorrelationId).IsEqualTo("req-12345");
      await Assert.That(validTransport.ResponseMetadata["X-Correlation-Id"]).IsEqualTo("req-12345");
   }

   [Test]
   public async Task ConcurrentDisposeNeverAcceptsAllZeroKeyForgedTokenAndBijectiveEscapingHolds()
   {
      var clock = new ManualTimeProvider();
      var zeroKey = new byte[32];
      var expUnix = clock.GetUtcNow().AddHours(1).ToUnixTimeSeconds();
      var forgedPayload = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"admin|Admin|t1|admin|*|{expUnix}|forged"));
      var zeroMac = HMACSHA256.HashData(zeroKey, forgedPayload);
      var zeroForgedToken = $"{Base64Url.EncodeToString(forgedPayload)}.{Base64Url.EncodeToString(zeroMac)}";

      for (var round = 0; round < 16; round++)
      {
         var auth = new HmacSessionAuthenticator(
            new HmacAuthOptions { SecretKey = "dispose-race-signing-secret-32b!", EnableVerifiedTokenCache = false },
            clock);

         var legit = auth.IssueToken(new PipelinePrincipal("u1", "U", "t1", ["member"], [], clock.GetUtcNow().AddHours(1)));
         var forgedAccepted = 0;

         var verifyTask = Task.Run(() =>
         {
            for (var i = 0; i < 200; i++)
            {
               if (auth.TryAuthenticate(zeroForgedToken, out _))
               {
                  Interlocked.Increment(ref forgedAccepted);
               }

               auth.TryAuthenticate(legit, out _);
            }
         });

         auth.Dispose();
         await verifyTask;

         await Assert.That(forgedAccepted).IsEqualTo(0);
         await Assert.That(auth.TryAuthenticate(legit, out _)).IsFalse();
      }

      using var escapeAuth = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = "escape-bijective-secret-32-byte!", MaxCachedTokens = 64 },
         clock);

      string[] trickyValues = ["%25", "%2525", "%257C", "%%7C", "%2C%7C%25", "a|b,c%d"];

      for (var i = 0; i < trickyValues.Length; i++)
      {
         var v = trickyValues[i];
         var tok = escapeAuth.IssueToken(new PipelinePrincipal(v, v, v, [v], [v], clock.GetUtcNow().AddHours(1), v));
         var ok = escapeAuth.TryAuthenticate(tok, out var resolved);

         await Assert.That(ok).IsTrue();
         await Assert.That(resolved!.UserId).IsEqualTo(v);
         await Assert.That(resolved.DisplayName).IsEqualTo(v);
         await Assert.That(resolved.TenantId).IsEqualTo(v);
         await Assert.That(resolved.TokenId).IsEqualTo(v);
         await Assert.That(resolved.HasRole(v)).IsTrue();
         await Assert.That(resolved.HasAllScopes([v])).IsTrue();
      }

      for (var i = 0; i < 300; i++)
      {
         var tok = escapeAuth.IssueToken(new PipelinePrincipal(
            string.Create(CultureInfo.InvariantCulture, $"cache-u-{i}"),
            "U",
            null,
            [],
            [],
            clock.GetUtcNow().AddSeconds(i < 150 ? 10 : 600)));

         await Assert.That(escapeAuth.TryAuthenticate(tok, out _)).IsTrue();
      }

      clock.Advance(TimeSpan.FromSeconds(20));

      for (var i = 300; i < 350; i++)
      {
         var tok = escapeAuth.IssueToken(new PipelinePrincipal(
            string.Create(CultureInfo.InvariantCulture, $"cache-u-{i}"),
            "U",
            null,
            [],
            [],
            clock.GetUtcNow().AddMinutes(10)));

         await Assert.That(escapeAuth.TryAuthenticate(tok, out _)).IsTrue();
      }
   }

   [Test]
   public async Task WeakKeysAreRejectedRawByteKeysWorkAndDiOptionsRetainNoSecrets()
   {
      var clock = new ManualTimeProvider();

      await Assert.That(() => new HmacSessionAuthenticator(new HmacAuthOptions { SecretKey = "too-short" }, clock))
         .Throws<ArgumentException>();
      await Assert.That(() => new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = "valid-primary-secret-key-32bytes!", PreviousSecretKeys = ["short-prev"] },
         clock))
         .Throws<ArgumentException>();
      await Assert.That(() => new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKeyBytes = new byte[16] },
         clock))
         .Throws<ArgumentException>();
      await Assert.That(() => new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKeyBytes = new byte[32], PreviousSecretKeyBytes = [new byte[16]] },
         clock))
         .Throws<ArgumentException>();

      var prevBytes = Enumerable.Range(1, 32).Select(static i => (byte)i).ToArray();
      var currBytes = Enumerable.Range(33, 32).Select(static i => (byte)i).ToArray();

      using var oldByteAuth = new HmacSessionAuthenticator(new HmacAuthOptions { SecretKeyBytes = prevBytes }, clock);
      using var newByteAuth = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKeyBytes = currBytes, PreviousSecretKeyBytes = [prevBytes] },
         clock);

      var oldTok = oldByteAuth.IssueToken(new PipelinePrincipal("u-b1", "Old", null, [], [], clock.GetUtcNow().AddHours(1)));
      var newTok = newByteAuth.IssueToken(new PipelinePrincipal("u-b2", "New", null, [], [], clock.GetUtcNow().AddHours(1)));

      await Assert.That(newByteAuth.TryAuthenticate(oldTok, out var rp1) && rp1!.UserId == "u-b1").IsTrue();
      await Assert.That(newByteAuth.TryAuthenticate(newTok, out var rp2) && rp2!.UserId == "u-b2").IsTrue();

      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseTimeProvider(clock)
         .UseHmacAuthentication(o =>
         {
            o.SecretKey = "di-singleton-secret-must-not-stay";
            o.PreviousSecretKeys = ["di-prev-secret-must-not-stay-32b!"];
            o.Issuer = "svc-a";
            o.Audience = "web";
         });

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var registeredOptions = provider.GetRequiredService<HmacAuthOptions>();
      var authenticator = provider.GetRequiredService<ITokenAuthenticator>();
      var issued = authenticator.IssueToken(new PipelinePrincipal("u-di", "Di", null, [], [], clock.GetUtcNow().AddHours(1)));

      await Assert.That(registeredOptions.SecretKey).IsEqualTo(string.Empty);
      await Assert.That(registeredOptions.PreviousSecretKeys.Length).IsEqualTo(0);
      await Assert.That(registeredOptions.SecretKeyBytes.IsEmpty).IsTrue();
      await Assert.That(registeredOptions.PreviousSecretKeyBytes.Length).IsEqualTo(0);
      await Assert.That(registeredOptions.Issuer).IsEqualTo("svc-a");
      await Assert.That(registeredOptions.Audience).IsEqualTo("web");
      await Assert.That(authenticator.TryAuthenticate(issued, out var diPrincipal) && diPrincipal!.UserId == "u-di").IsTrue();
   }

   [Test]
   public async Task IssuerAudienceMinIssuedAtAndVersionMarkerAreStrictlyEnforced()
   {
      var clock = new ManualTimeProvider();
      const string sharedSecret = "shared-domain-sep-secret-32bytes!";

      using var serviceA = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = sharedSecret, Issuer = "svc-a", Audience = "api-a" },
         clock);
      using var serviceB = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = sharedSecret, Issuer = "svc-b", Audience = "api-a" },
         clock);
      using var serviceNoClaims = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = sharedSecret },
         clock);

      var tokenA = serviceA.IssueToken(new PipelinePrincipal("u-1", "User", null, [], [], clock.GetUtcNow().AddHours(1)));

      await Assert.That(serviceA.TryAuthenticate(tokenA, out _)).IsTrue();
      await Assert.That(serviceB.TryAuthenticate(tokenA, out _)).IsFalse();
      await Assert.That(serviceNoClaims.TryAuthenticate(tokenA, out _)).IsFalse();

      clock.Advance(TimeSpan.FromMinutes(5));
      var cutoff = clock.GetUtcNow();
      var tokenAfterCutoff = serviceA.IssueToken(new PipelinePrincipal("u-2", "User2", null, [], [], clock.GetUtcNow().AddHours(1)));

      using var serviceACutoff = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = sharedSecret, Issuer = "svc-a", Audience = "api-a", MinIssuedAtUtc = cutoff },
         clock);

      await Assert.That(serviceACutoff.TryAuthenticate(tokenA, out _)).IsFalse();
      await Assert.That(serviceACutoff.TryAuthenticate(tokenAfterCutoff, out var p2) && p2!.UserId == "u-2").IsTrue();

      var nowUnix = clock.GetUtcNow().ToUnixTimeSeconds();
      var expUnix = clock.GetUtcNow().AddHours(1).ToUnixTimeSeconds();
      var wrongVersionPayload = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"v9|||{nowUnix}|u-1|User|t1|admin|read|{expUnix}|tok-v9"));
      var wrongVersionMac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(sharedSecret), wrongVersionPayload);
      var wrongVersionToken = $"{Base64Url.EncodeToString(wrongVersionPayload)}.{Base64Url.EncodeToString(wrongVersionMac)}";

      var unversionedPayload = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"u-1|User|t1|admin|read|{expUnix}|tok-unver"));
      var unversionedMac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(sharedSecret), unversionedPayload);
      var unversionedToken = $"{Base64Url.EncodeToString(unversionedPayload)}.{Base64Url.EncodeToString(unversionedMac)}";

      await Assert.That(serviceNoClaims.TryAuthenticate(wrongVersionToken, out _)).IsFalse();
      await Assert.That(serviceNoClaims.TryAuthenticate(unversionedToken, out _)).IsFalse();
   }

   [Test]
   public async Task PrePopulatedPrincipalRevalidatesExpiryAndRevocationAndCopiesRoleScopeArrays()
   {
      var clock = new ManualTimeProvider();
      var mutableRoles = new[] { "member" };
      var mutableScopes = new[] { "read" };
      var principal = new PipelinePrincipal("u-imm", "Imm", "t1", mutableRoles, mutableScopes, clock.GetUtcNow().AddMinutes(10), "jti-prepop");

      mutableRoles[0] = "admin";
      mutableScopes[0] = "admin:all";

      await Assert.That(principal.HasRole("member")).IsTrue();
      await Assert.That(principal.HasRole("admin")).IsFalse();
      await Assert.That(principal.HasAllScopes(["read"])).IsTrue();
      await Assert.That(principal.HasAllScopes(["admin:all"])).IsFalse();

      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseTimeProvider(clock)
         .UseHmacAuthentication(o => o.SecretKey = "prepop-revalidation-key-32bytes!");

      await using var provider = services.BuildServiceProvider();
      var revocations = provider.GetRequiredService<ITokenRevocationStore>();

      var ctx = new PipelineContext();
      ctx.Initialize(new InMemoryTransportContext(), 0);
      ctx.Principal = principal;

      await Assert.That(PipelineContextHelper.TryAuthorize(ctx, provider, AuthorizationRequirement.AuthenticatedOnly, out _)).IsTrue();

      revocations.Revoke("jti-prepop", clock.GetUtcNow().AddHours(1));

      await Assert.That(PipelineContextHelper.TryAuthorize(ctx, provider, AuthorizationRequirement.AuthenticatedOnly, out var revErr)).IsFalse();
      await Assert.That(revErr.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
      await Assert.That(ctx.IsAuthenticated).IsFalse();

      var expPrincipal = new PipelinePrincipal("u-exp", "Exp", "t1", ["member"], [], clock.GetUtcNow().AddMinutes(5), "jti-exp");
      ctx.Principal = expPrincipal;

      clock.Advance(TimeSpan.FromMinutes(6));

      await Assert.That(PipelineContextHelper.TryAuthorize(ctx, provider, AuthorizationRequirement.AuthenticatedOnly, out var expErr)).IsFalse();
      await Assert.That(expErr.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
      await Assert.That(ctx.IsAuthenticated).IsFalse();
   }
}
