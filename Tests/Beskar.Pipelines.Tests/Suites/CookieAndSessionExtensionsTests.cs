using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Models;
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
}
