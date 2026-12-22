using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using Beskar.Pipelines.AspNetCore.Http;
using Beskar.Pipelines.AspNetCore.Tests.Fixtures;
using Beskar.Pipelines.AspNetCore.Transport;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.AspNetCore.Http;

namespace Beskar.Pipelines.AspNetCore.Tests.Suites;

public sealed class AspNetTransportAndBindingTests
{
   [Test]
   public async Task AspNetTransportPoolRejectsNullAndHandlesDoubleDisposeSafely()
   {
      var pool = new AspNetTransportPool(maxSize: 4);

      await Assert.That(() => pool.Rent(null!)).Throws<ArgumentNullException>();

      var http1 = new DefaultHttpContext();
      var http2 = new DefaultHttpContext();

      var lease = pool.Rent(http1);
      var first = lease.Transport;
      lease.Dispose();
      lease.Dispose();

      using var lease1 = pool.Rent(http1);
      using var lease2 = pool.Rent(http2);

      await Assert.That(ReferenceEquals(lease1.Transport, first)).IsTrue();
      await Assert.That(ReferenceEquals(lease1.Transport, lease2.Transport)).IsFalse();
   }

   [Test]
   public async Task AspNetTransportReadsAndWritesHeadersCookiesAndPipes()
   {
      var http = new DefaultHttpContext();
      http.Request.Headers["X-Custom"] = "val-1";
      http.Request.Headers.Cookie = "sid=tok123; theme=dark";
      http.Request.ContentType = "application/octet-stream";

      var transport = http.ToPipelineTransport();

      await Assert.That(transport.TransportName).IsEqualTo("aspnet");
      await Assert.That(transport.TryGetMetadata("X-Custom", out var custom)).IsTrue();
      await Assert.That(custom).IsEqualTo("val-1");
      await Assert.That(transport.TryGetFeature<ICookieTransport>(out var cookies)).IsTrue();
      await Assert.That(cookies!.TryGetCookie("sid", out var sid)).IsTrue();
      await Assert.That(sid).IsEqualTo("tok123");
      await Assert.That(transport.TryGetFeature<IInputPipeTransport>(out _)).IsTrue();
      await Assert.That(transport.TryGetFeature<IOutputPipeTransport>(out var output)).IsTrue();

      cookies.SetCookie("beskar_sid", "abc", CookieSpec.SecureSession(TimeSpan.FromMinutes(10)));
      cookies.DeleteCookie("old_sid");
      transport.SetResponseMetadata("X-Test", "ok");
      output!.SetContentType("text/plain");

      await Assert.That(http.Response.Headers["X-Test"].ToString()).IsEqualTo("ok");
      await Assert.That(http.Response.ContentType).IsEqualTo("text/plain");
      await Assert.That(http.Response.Headers.SetCookie.Count).IsEqualTo(2);
   }

   [Test]
   public async Task BindingHelperParsesAllScalarTypesNullablesAndDefinedEnums()
   {
      var guid = Guid.NewGuid();

      await Assert.That(PipelineHttpBindingHelper.TryParseBoolean("true", out var bVal) && bVal).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseInt32("42", out var iVal) && iVal == 42).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseInt64("9999999999", out var lVal) && lVal == 9999999999L).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseDouble("3.5", out var dVal) && dVal == 3.5d).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseDecimal("19.99", out var mVal) && mVal == 19.99m).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseGuid(guid.ToString("D", CultureInfo.InvariantCulture), out var gVal) && gVal == guid).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseDateTimeOffset("2026-06-15T12:00:00Z", out _)).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseDateOnly("2026-06-15", out var dateVal) && dateVal == new DateOnly(2026, 6, 15)).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseTimeOnly("14:30:00", out var tVal) && tVal == new TimeOnly(14, 30, 0)).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseEnum<TestPriority>("High", out var eVal) && eVal == TestPriority.High).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseEnum<TestPriority>("999", out _)).IsFalse();
      await Assert.That(PipelineHttpBindingHelper.TryParseInt32("not-a-number", out _)).IsFalse();
   }

   [Test]
   public async Task HttpExtensionsMapAllErrorKindsWriteRetryAfterAndStreamSse()
   {
      await Assert.That(PipelineHttpExtensions.MapStatusCode(PipelineErrorKind.Validation)).IsEqualTo(400);
      await Assert.That(PipelineHttpExtensions.MapStatusCode(PipelineErrorKind.Unauthorized)).IsEqualTo(401);
      await Assert.That(PipelineHttpExtensions.MapStatusCode(PipelineErrorKind.Forbidden)).IsEqualTo(403);
      await Assert.That(PipelineHttpExtensions.MapStatusCode(PipelineErrorKind.NotFound)).IsEqualTo(404);
      await Assert.That(PipelineHttpExtensions.MapStatusCode(PipelineErrorKind.Conflict)).IsEqualTo(409);
      await Assert.That(PipelineHttpExtensions.MapStatusCode(PipelineErrorKind.RateLimited)).IsEqualTo(429);
      await Assert.That(PipelineHttpExtensions.MapStatusCode(PipelineErrorKind.Unavailable)).IsEqualTo(503);
      await Assert.That(PipelineHttpExtensions.MapStatusCode(PipelineErrorKind.Unexpected)).IsEqualTo(500);

      var httpErr = new DefaultHttpContext();
      httpErr.Response.Body = new MemoryStream();
      await httpErr.WritePipelineErrorAsync(PipelineError.RateLimited("rl.hit", "Slow down.", 15));

      await Assert.That(httpErr.Response.StatusCode).IsEqualTo(429);
      await Assert.That(httpErr.Response.Headers.RetryAfter.ToString()).IsEqualTo("15");

      var httpUnit = new DefaultHttpContext();
      await httpUnit.WritePipelineUnitResultAsync(PipelineUnit.Ok);
      await Assert.That(httpUnit.Response.StatusCode).IsEqualTo(204);

      var httpSse = new DefaultHttpContext();
      var sseStream = new MemoryStream();
      httpSse.Response.Body = sseStream;

      await httpSse.WriteServerSentEventsAsync(YieldTwo(), AspNetJsonContext.Default.Int32, "tick");

      var sseText = Encoding.UTF8.GetString(sseStream.ToArray());

      await Assert.That(httpSse.Response.ContentType).IsEqualTo("text/event-stream; charset=utf-8");
      await Assert.That(httpSse.Response.Headers.CacheControl.ToString()).IsEqualTo("no-cache, no-store");
      await Assert.That(sseText).IsEqualTo("event: tick\ndata: 10\n\nevent: tick\ndata: 20\n\n");
   }

   [Test]
   public async Task RentPipelineTransportBindsHttpContextPropagatesMetadataAndReturnsCleanly()
   {
      var http1 = new DefaultHttpContext();
      http1.Request.Headers["X-Correlation-Id"] = "rent-corr-1";
      http1.Request.Headers["Accept-Language"] = "de-DE";

      using (var lease = http1.RentPipelineTransport())
      {
         await Assert.That(lease.Transport.CorrelationId).IsEqualTo("rent-corr-1");
         await Assert.That(lease.Transport.TryGetMetadata("Accept-Language", out var lang) && lang == "de-DE").IsTrue();
         lease.Transport.SetResponseMetadata("X-Test-Rent", "ok");
      }

      await Assert.That(http1.Response.Headers["X-Test-Rent"].ToString()).IsEqualTo("ok");

      var http2 = new DefaultHttpContext();
      http2.Request.Headers["X-Correlation-Id"] = "rent-corr-2";

      using (var lease2 = http2.RentPipelineTransport())
      {
         await Assert.That(lease2.Transport.CorrelationId).IsEqualTo("rent-corr-2");
         await Assert.That(lease2.Transport.TryGetMetadata("Accept-Language", out _)).IsFalse();
      }
   }

   private static async IAsyncEnumerable<int> YieldTwo()
   {
      await Task.Yield();
      yield return 10;
      yield return 20;
   }
}
