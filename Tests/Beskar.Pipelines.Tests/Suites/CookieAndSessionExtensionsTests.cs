using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Dispatch;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class CookieAndSessionExtensionsTests
{
   [Test]
   [Arguments("a=1", "a", true, "1")]
   [Arguments("a=1; b=2; c=3", "b", true, "2")]
   [Arguments("a=1; b=2; c=3", "c", true, "3")]
   [Arguments("  a = 1 ;  b = two  ", "b", true, "two")]
   [Arguments("tok=abc==def", "tok", true, "abc==def")]
   [Arguments("empty=", "empty", true, "")]
   [Arguments(";;;a=1;;;", "a", true, "1")]
   [Arguments("malformed; a=1", "a", true, "1")]
   [Arguments("=novalue; a=1", "a", true, "1")]
   [Arguments("a=1; a=2", "a", true, "1")]
   [Arguments("A=1", "a", false, null)]
   [Arguments("a=1; b=2", "missing", false, null)]
   [Arguments("", "a", false, null)]
   [Arguments("a=1", "", false, null)]
   [Arguments("   ;   ", "a", false, null)]
   [Arguments("noequals", "noequals", false, null)]
   public async Task RawHttpCookieFormatterTryFindCookieHandlesRfc6265EdgeCases(
      string header,
      string name,
      bool expectedFound,
      string? expectedValue)
   {
      var found = RawHttpCookieFormatter.TryFindCookie(header.AsSpan(), name.AsSpan(), out var actual);

      await Assert.That(found).IsEqualTo(expectedFound);
      await Assert.That(actual).IsEqualTo(expectedValue);
   }

   [Test]
   [MatrixDataSource]
   public async Task FormatSetCookieProducesExpectedRfc6265AttributesAcrossFlagMatrix(
      [Matrix(true, false)] bool secure,
      [Matrix(true, false)] bool httpOnly,
      [Matrix(CookieSameSite.Unspecified, CookieSameSite.None, CookieSameSite.Lax, CookieSameSite.Strict)] CookieSameSite sameSite,
      [Matrix(null, 0, 600)] int? maxAgeSeconds)
   {
      var spec = new CookieSpec(
         MaxAge: maxAgeSeconds.HasValue ? TimeSpan.FromSeconds(maxAgeSeconds.Value) : null,
         Path: "/app",
         Domain: "api.example.com",
         HttpOnly: httpOnly,
         Secure: secure,
         SameSite: sameSite);

      if (!secure && sameSite == CookieSameSite.None)
      {
         await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("sid", "tok123", in spec)).Throws<ArgumentException>();
         return;
      }

      var formatted = RawHttpCookieFormatter.FormatSetCookie("sid", "tok123", in spec);

      await Assert.That(formatted.StartsWith("sid=tok123", StringComparison.Ordinal)).IsTrue();
      await Assert.That(formatted.Contains("; Path=/app", StringComparison.Ordinal)).IsTrue();
      await Assert.That(formatted.Contains("; Domain=api.example.com", StringComparison.Ordinal)).IsTrue();
      await Assert.That(formatted.Contains("; Secure", StringComparison.Ordinal)).IsEqualTo(secure);
      await Assert.That(formatted.Contains("; HttpOnly", StringComparison.Ordinal)).IsEqualTo(httpOnly);
      await Assert.That(formatted.Contains("; Max-Age=", StringComparison.Ordinal)).IsEqualTo(maxAgeSeconds.HasValue);

      var expectedSameSite = sameSite switch
      {
         CookieSameSite.None => "; SameSite=None",
         CookieSameSite.Lax => "; SameSite=Lax",
         CookieSameSite.Strict => "; SameSite=Strict",
         _ => null
      };

      if (expectedSameSite is not null)
      {
         await Assert.That(formatted.Contains(expectedSameSite, StringComparison.Ordinal)).IsTrue();
      }
      else
      {
         await Assert.That(formatted.Contains("SameSite=", StringComparison.Ordinal)).IsFalse();
      }
   }

   [Test]
   [Arguments("sid", "", null, "sid=; Max-Age=0; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Path=/")]
   [Arguments("sid", "/v1", null, "sid=; Max-Age=0; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Path=/v1")]
   [Arguments("sid", "/v1", "example.com", "sid=; Max-Age=0; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Path=/v1; Domain=example.com")]
   public async Task FormatDeleteCookieHandlesDefaultPathCustomPathAndDomain(
      string name,
      string path,
      string? domain,
      string expected)
   {
      var formatted = RawHttpCookieFormatter.FormatDeleteCookie(name, path, domain);
      await Assert.That(formatted).IsEqualTo(expected);
   }

   [Test]
   [Arguments("", "v", "/", null)]
   [Arguments("   ", "v", "/", null)]
   [Arguments("a\rb", "v", "/", null)]
   [Arguments("a\nb", "v", "/", null)]
   [Arguments("a\0b", "v", "/", null)]
   [Arguments("a;b", "v", "/", null)]
   [Arguments("a=b", "v", "/", null)]
   [Arguments("a b", "v", "/", null)]
   [Arguments("a\tb", "v", "/", null)]
   [Arguments("ok", "v\r\n", "/", null)]
   [Arguments("ok", "v\0", "/", null)]
   [Arguments("ok", "v;HttpOnly", "/", null)]
   [Arguments("ok", "v", "/\r", null)]
   [Arguments("ok", "v", "/;bad", null)]
   [Arguments("ok", "v", "/", "d\n.com")]
   [Arguments("ok", "v", "/", "d;bad.com")]
   [Arguments("bad(name)", "v", "/", null)]
   [Arguments("bad@name", "v", "/", null)]
   [Arguments("bad/name", "v", "/", null)]
   [Arguments("bad\u001Bname", "v", "/", null)]
   [Arguments("bad\u00E9name", "v", "/", null)]
   [Arguments("ok", "val\"quote", "/", null)]
   [Arguments("ok", "val,comma", "/", null)]
   [Arguments("ok", "val\\slash", "/", null)]
   [Arguments("ok", "val space", "/", null)]
   [Arguments("ok", "val\u001Besc", "/", null)]
   [Arguments("ok", "val\u0085nel", "/", null)]
   [Arguments("ok", "v", "/\u00E9", null)]
   [Arguments("ok", "v", "/", "bad domain.com")]
   [Arguments("ok", "v", "/", "bad/domain.com")]
   public async Task FormatSetCookieRejectsEveryInjectionAndDelimiterVector(
      string name,
      string value,
      string path,
      string? domain)
   {
      var spec = new CookieSpec(Path: path, Domain: domain);
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie(name, value, in spec)).Throws<ArgumentException>();
   }

   [Test]
   [MatrixDataSource]
   public async Task PipelineSessionExtensionsWriteAndClearOnCookieAndNonCookieTransports(
      [Matrix(true, false)] bool useCookieTransport,
      [Matrix(true, false)] bool secureCookie,
      [Matrix(true, false)] bool authenticatedWithRevocation)
   {
      var clock = new ManualTimeProvider();
      var revocations = new InMemoryTokenRevocationStore(clock);
      var options = new HmacAuthOptions
      {
         SecretKey = "session-ext-test-secret-32bytes!",
         CookieName = "my_sid",
         FallbackTokenMetadataKey = "X-My-Token",
         TokenLifetime = TimeSpan.FromMinutes(20)
      };

      var exp = clock.GetUtcNow().AddMinutes(20);
      var ctx = new PipelineContext();

      if (useCookieTransport)
      {
         var rawHttp = new RawHttpTransportContext();
         ctx.Initialize(rawHttp, 0);

         if (authenticatedWithRevocation)
         {
            ctx.Principal = new PipelinePrincipal("u-1", "U", "t1", [], [], exp, "jti-session");
         }

         ctx.WriteSessionToken("tok-abc", options, secureCookie);

         await Assert.That(rawHttp.SetCookieHeaders.Count).IsEqualTo(1);
         await Assert.That(rawHttp.SetCookieHeaders[0].Contains("my_sid=tok-abc", StringComparison.Ordinal)).IsTrue();
         await Assert.That(rawHttp.SetCookieHeaders[0].Contains("; Secure", StringComparison.Ordinal)).IsEqualTo(secureCookie);
         await Assert.That(rawHttp.SetCookieHeaders[0].Contains("; HttpOnly", StringComparison.Ordinal)).IsTrue();

         ctx.ClearSessionToken(options, authenticatedWithRevocation ? revocations : null);

         await Assert.That(rawHttp.SetCookieHeaders.Count).IsEqualTo(2);
         await Assert.That(rawHttp.SetCookieHeaders[1].StartsWith("my_sid=; Max-Age=0", StringComparison.Ordinal)).IsTrue();
         await Assert.That(revocations.IsRevoked("jti-session")).IsEqualTo(authenticatedWithRevocation);
      }
      else
      {
         var ws = new WebSocketTransportContext();
         ctx.Initialize(ws, 0);

         if (authenticatedWithRevocation)
         {
            ctx.Principal = new PipelinePrincipal("u-1", "U", "t1", [], [], exp, "jti-ws");
         }

         ctx.WriteSessionToken("tok-ws", options, secureCookie);
         await Assert.That(ws.ResponseHeaders["X-My-Token"]).IsEqualTo("tok-ws");

         ctx.ClearSessionToken(options, authenticatedWithRevocation ? revocations : null);
         await Assert.That(ws.ResponseHeaders["X-My-Token"]).IsEqualTo(string.Empty);
         await Assert.That(revocations.IsRevoked("jti-ws")).IsEqualTo(authenticatedWithRevocation);
      }
   }

   [Test]
   public async Task PipelineSessionExtensionsValidateNullAndBlankArguments()
   {
      var options = new HmacAuthOptions { SecretKey = "session-null-test-secret-32byte!" };
      var ctx = new PipelineContext();
      ctx.Initialize(new InMemoryTransportContext(), 0);

      await Assert.That(() => ((PipelineContext)null!).WriteSessionToken("tok", options)).Throws<ArgumentNullException>();
      await Assert.That(() => ctx.WriteSessionToken("   ", options)).Throws<ArgumentException>();
      await Assert.That(() => ctx.WriteSessionToken("tok", null!)).Throws<ArgumentNullException>();
      await Assert.That(() => ((PipelineContext)null!).ClearSessionToken(options)).Throws<ArgumentNullException>();
      await Assert.That(() => ctx.ClearSessionToken(null!)).Throws<ArgumentNullException>();
   }

   [Test]
   public async Task CookieFormatterEnforcesHostAndSecurePrefixInvariantsOnSetAndDelete()
   {
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("__Secure-sid", "tok", new CookieSpec(Secure: false)))
         .Throws<ArgumentException>();
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("__Host-sid", "tok", new CookieSpec(Secure: false, Path: "/")))
         .Throws<ArgumentException>();
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("__Host-sid", "tok", new CookieSpec(Secure: true, Path: "/app")))
         .Throws<ArgumentException>();
      await Assert.That(() => RawHttpCookieFormatter.FormatSetCookie("__Host-sid", "tok", new CookieSpec(Secure: true, Path: "/", Domain: "example.com")))
         .Throws<ArgumentException>();

      var validHost = RawHttpCookieFormatter.FormatSetCookie("__Host-sid", "tok", CookieSpec.SecureSession(TimeSpan.FromMinutes(10), secure: true));
      await Assert.That(validHost.Contains("; Secure; HttpOnly; SameSite=Lax", StringComparison.Ordinal)).IsTrue();

      var deletedHost = RawHttpCookieFormatter.FormatDeleteCookie("__Host-sid");
      await Assert.That(deletedHost.Contains("; Secure", StringComparison.Ordinal)).IsTrue();

      var deletedWithSpec = RawHttpCookieFormatter.FormatDeleteCookie("sid", CookieSpec.SecureSession(TimeSpan.Zero, secure: true));
      await Assert.That(deletedWithSpec.Contains("; Secure; HttpOnly; SameSite=Lax", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task CookieAuthenticatedUnsafeMethodsEnforceCsrfOriginAndFetchSiteProtection()
   {
      var clock = new ManualTimeProvider();
      var options = new HmacAuthOptions
      {
         SecretKey = "csrf-test-signing-secret-32byte!",
         AllowedCookieOrigins = ["https://spa.trusted.example"]
      };

      using var authenticator = new HmacSessionAuthenticator(options, clock);
      var localizer = new DictionaryPipelineLocalizer();
      var token = authenticator.IssueToken(new PipelinePrincipal("u-csrf", "User", "t1", ["admin"], [], clock.GetUtcNow().AddHours(1)));

      var crossSite = new RawHttpTransportContext()
         .WithRequestOrigin("POST", "https", "api.example.com")
         .WithHeader("Cookie", $"beskar_sid={token}")
         .WithHeader("Sec-Fetch-Site", "cross-site")
         .WithHeader("Origin", "https://evil.example");
      var crossCtx = new PipelineContext();
      crossCtx.Initialize(crossSite, 0);

      var crossOk = PipelineContextHelper.TryAuthorizeCore(crossCtx, authenticator, options, localizer, null, AuthorizationRequirement.AuthenticatedOnly, out var crossErr);
      await Assert.That(crossOk).IsFalse();
      await Assert.That(crossErr.Kind).IsEqualTo(PipelineErrorKind.Forbidden);
      await Assert.That(crossErr.Code).IsEqualTo("auth.csrf_rejected");

      var sameSiteSubdomain = new RawHttpTransportContext()
         .WithRequestOrigin("POST", "https", "api.example.com")
         .WithHeader("Cookie", $"beskar_sid={token}")
         .WithHeader("Sec-Fetch-Site", "same-site")
         .WithHeader("Origin", "https://sub.example.com");
      var subCtx = new PipelineContext();
      subCtx.Initialize(sameSiteSubdomain, 0);

      var subOk = PipelineContextHelper.TryAuthorizeCore(subCtx, authenticator, options, localizer, null, AuthorizationRequirement.AuthenticatedOnly, out var subErr);
      await Assert.That(subOk).IsFalse();
      await Assert.That(subErr.Code).IsEqualTo("auth.csrf_rejected");

      var nullOrigin = new RawHttpTransportContext()
         .WithRequestOrigin("DELETE", "https", "api.example.com")
         .WithHeader("Cookie", $"beskar_sid={token}")
         .WithHeader("Origin", "null");
      var nullOriginCtx = new PipelineContext();
      nullOriginCtx.Initialize(nullOrigin, 0);

      var nullOriginOk = PipelineContextHelper.TryAuthorizeCore(nullOriginCtx, authenticator, options, localizer, null, AuthorizationRequirement.AuthenticatedOnly, out _);
      await Assert.That(nullOriginOk).IsFalse();

      var sameOrigin = new RawHttpTransportContext()
         .WithRequestOrigin("POST", "https", "api.example.com")
         .WithHeader("Cookie", $"beskar_sid={token}")
         .WithHeader("Sec-Fetch-Site", "same-origin")
         .WithHeader("Origin", "https://api.example.com");
      var sameCtx = new PipelineContext();
      sameCtx.Initialize(sameOrigin, 0);

      var sameOk = PipelineContextHelper.TryAuthorizeCore(sameCtx, authenticator, options, localizer, null, AuthorizationRequirement.AuthenticatedOnly, out _);
      await Assert.That(sameOk).IsTrue();

      var allowedCross = new RawHttpTransportContext()
         .WithRequestOrigin("POST", "https", "api.example.com")
         .WithHeader("Cookie", $"beskar_sid={token}")
         .WithHeader("Sec-Fetch-Site", "cross-site")
         .WithHeader("Origin", "https://spa.trusted.example");
      var allowedCrossCtx = new PipelineContext();
      allowedCrossCtx.Initialize(allowedCross, 0);

      var allowedCrossOk = PipelineContextHelper.TryAuthorizeCore(allowedCrossCtx, authenticator, options, localizer, null, AuthorizationRequirement.AuthenticatedOnly, out _);
      await Assert.That(allowedCrossOk).IsTrue();

      var bearerCross = new RawHttpTransportContext()
         .WithRequestOrigin("POST", "https", "api.example.com")
         .WithHeader("Authorization", $"Bearer {token}")
         .WithHeader("Sec-Fetch-Site", "cross-site")
         .WithHeader("Origin", "https://evil.example");
      var bearerCtx = new PipelineContext();
      bearerCtx.Initialize(bearerCross, 0);

      var bearerOk = PipelineContextHelper.TryAuthorizeCore(bearerCtx, authenticator, options, localizer, null, AuthorizationRequirement.AuthenticatedOnly, out _);
      await Assert.That(bearerOk).IsTrue();

      var safeGet = new RawHttpTransportContext()
         .WithRequestOrigin("GET", "https", "api.example.com")
         .WithHeader("Cookie", $"beskar_sid={token}")
         .WithHeader("Sec-Fetch-Site", "cross-site");
      var getCtx = new PipelineContext();
      getCtx.Initialize(safeGet, 0);

      var getOk = PipelineContextHelper.TryAuthorizeCore(getCtx, authenticator, options, localizer, null, AuthorizationRequirement.AuthenticatedOnly, out _);
      await Assert.That(getOk).IsTrue();

      var strictOptions = new HmacAuthOptions
      {
         SecretKey = options.SecretKey,
         RequireBrowserOriginHeadersForCookieWrites = true
      };

      var noHeaders = new RawHttpTransportContext()
         .WithRequestOrigin("POST", "https", "api.example.com")
         .WithHeader("Cookie", $"beskar_sid={token}");
      var strictCtx = new PipelineContext();
      strictCtx.Initialize(noHeaders, 0);

      var strictOk = PipelineContextHelper.TryAuthorizeCore(strictCtx, authenticator, strictOptions, localizer, null, AuthorizationRequirement.AuthenticatedOnly, out var strictErr);
      await Assert.That(strictOk).IsFalse();
      await Assert.That(strictErr.Code).IsEqualTo("auth.csrf_rejected");
   }
}
