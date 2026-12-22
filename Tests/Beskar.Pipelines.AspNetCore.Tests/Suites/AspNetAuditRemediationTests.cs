using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Beskar.Pipelines.AspNetCore.Http;
using Beskar.Pipelines.AspNetCore.Tests.Fixtures;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.AspNetCore.Http;

namespace Beskar.Pipelines.AspNetCore.Tests.Suites;

public sealed class AspNetAuditRemediationTests
{
   [Test]
   public async Task SetCookieAndDeleteCookieValidateNullNamePathInjectionAndCaseInsensitivePrefixes()
   {
      var http = new DefaultHttpContext();
      var transport = http.ToPipelineTransport();

      await Assert.That(() => transport.SetCookie(null!, "v")).Throws<ArgumentNullException>();
      await Assert.That(() => transport.SetCookie("sid", null!)).Throws<ArgumentNullException>();
      await Assert.That(() => transport.SetCookie("sid", "v", new CookieSpec(Path: "/; Domain=evil.com"))).Throws<ArgumentException>();
      await Assert.That(() => transport.DeleteCookie("sid", path: "/; HttpOnly")).Throws<ArgumentException>();
      await Assert.That(() => transport.DeleteCookie("sid", new CookieSpec(Domain: "example.com; Path=/x"))).Throws<ArgumentException>();
      await Assert.That(() => transport.SetCookie("__host-sid", "v", new CookieSpec(Secure: false, Path: "/"))).Throws<ArgumentException>();
      await Assert.That(() => transport.SetCookie("__secure-sid", "v", new CookieSpec(Secure: false, Path: "/"))).Throws<ArgumentException>();

      transport.DeleteCookie("__host-sid", new CookieSpec(Secure: false, Path: "/"));
      await Assert.That(http.Response.Headers.SetCookie.ToString().Contains("secure", StringComparison.OrdinalIgnoreCase)).IsTrue();
   }

   [Test]
   public async Task BindingHelperDefaultsOffsetlessDateTimeOffsetToUtcSupportsFlagsEnumsAndSpanParsables()
   {
      await Assert.That(PipelineHttpBindingHelper.TryParseDateTimeOffset("2026-06-15T12:00:00", out var offsetless)).IsTrue();
      await Assert.That(offsetless.Offset).IsEqualTo(TimeSpan.Zero);

      await Assert.That(PipelineHttpBindingHelper.TryParseDateTimeOffset("2026-06-15T12:00:00+02:00", out var withOffset)).IsTrue();
      await Assert.That(withOffset.Offset).IsEqualTo(TimeSpan.FromHours(2));

      await Assert.That(PipelineHttpBindingHelper.TryParseEnum<TestPermissionFlags>("Read, Write", out var combined)).IsTrue();
      await Assert.That(combined).IsEqualTo(TestPermissionFlags.Read | TestPermissionFlags.Write);
      await Assert.That(PipelineHttpBindingHelper.TryParseEnum<TestPermissionFlags>("999", out _)).IsFalse();
      await Assert.That(PipelineHttpBindingHelper.TryParseEnum<TestPermissionFlags>("0", out _)).IsFalse();

      await Assert.That(PipelineHttpBindingHelper.TryParseSpanParsable<char>("A", out var ch) && ch == 'A').IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseSpanParsable<IPAddress>("127.0.0.1", out var ip) && IPAddress.Loopback.Equals(ip)).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseSpanParsable<IPAddress>(null, out _)).IsFalse();
   }

   [Test]
   public async Task SseBuffersFramesReturns500JsonOnFirstItemFailureAndBlocksNewlineInjection()
   {
      var options = new JsonSerializerOptions();
      options.Converters.Add(new ThrowingSseItemConverter());
      options.Converters.Add(new NewlineInjectingSseItemConverter());
      var ctx = new RemediationSseJsonContext(options);

      var httpFirstFail = new DefaultHttpContext();
      var firstBody = new MemoryStream();
      httpFirstFail.Response.Body = firstBody;

      await httpFirstFail.WriteServerSentEventsAsync(YieldItems(new ThrowingSseItem(1, true)), ctx.ThrowingSseItem, "tick");

      var firstJson = Encoding.UTF8.GetString(firstBody.ToArray());
      await Assert.That(httpFirstFail.Response.StatusCode).IsEqualTo(StatusCodes.Status500InternalServerError);
      await Assert.That(firstJson.Contains("pipeline.unexpected", StringComparison.Ordinal)).IsTrue();

      var httpSecondFail = new DefaultHttpContext();
      var secondBody = new MemoryStream();
      httpSecondFail.Response.Body = secondBody;

      await httpSecondFail.WriteServerSentEventsAsync(
         YieldItems(new ThrowingSseItem(1, false), new ThrowingSseItem(2, true)),
         ctx.ThrowingSseItem,
         "tick");

      var secondText = Encoding.UTF8.GetString(secondBody.ToArray());
      await Assert.That(secondText).IsEqualTo("event: tick\ndata: {\"id\":1}\n\n");

      var httpInject = new DefaultHttpContext();
      var injectBody = new MemoryStream();
      httpInject.Response.Body = injectBody;

      await httpInject.WriteServerSentEventsAsync(
         YieldNewlineItems(new NewlineInjectingSseItem("{\"a\":1}\nevent: forged\ndata: {}")),
         ctx.NewlineInjectingSseItem,
         "tick");

      var injectText = Encoding.UTF8.GetString(injectBody.ToArray());
      await Assert.That(httpInject.Response.StatusCode).IsEqualTo(StatusCodes.Status500InternalServerError);
      await Assert.That(injectText.Contains("forged", StringComparison.Ordinal)).IsFalse();
   }

   [Test]
   public async Task AspNetTransportSanitizesInvalidCorrelationHeaderAndEmitsPunycodeHost()
   {
      var http = new DefaultHttpContext();
      http.Request.Headers["X-Correlation-Id"] = "bad\r\nid";
      http.Request.Host = new HostString("bücher.example", 8443);

      var transport = http.ToPipelineTransport();

      await Assert.That(transport.CorrelationId).IsEqualTo(string.Empty);
      await Assert.That(transport.Host).IsEqualTo("xn--bcher-kva.example:8443");
   }

   private static async IAsyncEnumerable<ThrowingSseItem> YieldItems(params ThrowingSseItem[] items)
   {
      for (var i = 0; i < items.Length; i++)
      {
         await Task.Yield();
         yield return items[i];
      }
   }

   private static async IAsyncEnumerable<NewlineInjectingSseItem> YieldNewlineItems(params NewlineInjectingSseItem[] items)
   {
      for (var i = 0; i < items.Length; i++)
      {
         await Task.Yield();
         yield return items[i];
      }
   }
}
