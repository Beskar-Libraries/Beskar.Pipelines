using System.Globalization;
using System.Text;
using Beskar.Pipelines.AspNetCore.Http;
using Beskar.Pipelines.AspNetCore.Tests.Fixtures;
using Beskar.Pipelines.AspNetCore.Transport;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.AspNetCore.Http;

namespace Beskar.Pipelines.AspNetCore.Tests.Suites;

public sealed class AspNetBindingAndMappingMatrixTests
{
   [Test]
   [Arguments("0", true, 0)]
   [Arguments("42", true, 42)]
   [Arguments("-42", true, -42)]
   [Arguments("2147483647", true, int.MaxValue)]
   [Arguments("-2147483648", true, int.MinValue)]
   [Arguments("2147483648", false, 0)]
   [Arguments("3.14", false, 0)]
   [Arguments("abc", false, 0)]
   [Arguments("", false, 0)]
   [Arguments(null, false, 0)]
   public async Task TryParseInt32HandlesValidOverflowAndInvalidInputs(string? raw, bool expectedOk, int expectedVal)
   {
      var ok = PipelineHttpBindingHelper.TryParseInt32(raw, out var val);

      await Assert.That(ok).IsEqualTo(expectedOk);
      await Assert.That(val).IsEqualTo(expectedVal);
   }

   [Test]
   [Arguments("0", true, 0L)]
   [Arguments("9223372036854775807", true, long.MaxValue)]
   [Arguments("-9223372036854775808", true, long.MinValue)]
   [Arguments("9223372036854775808", false, 0L)]
   [Arguments("12.5", false, 0L)]
   [Arguments("nope", false, 0L)]
   [Arguments("", false, 0L)]
   [Arguments(null, false, 0L)]
   public async Task TryParseInt64HandlesValidOverflowAndInvalidInputs(string? raw, bool expectedOk, long expectedVal)
   {
      var ok = PipelineHttpBindingHelper.TryParseInt64(raw, out var val);

      await Assert.That(ok).IsEqualTo(expectedOk);
      await Assert.That(val).IsEqualTo(expectedVal);
   }

   [Test]
   [Arguments("true", true, true)]
   [Arguments("TRUE", true, true)]
   [Arguments("false", true, false)]
   [Arguments("False", true, false)]
   [Arguments("1", false, false)]
   [Arguments("0", false, false)]
   [Arguments("yes", false, false)]
   [Arguments("", false, false)]
   [Arguments(null, false, false)]
   public async Task TryParseBooleanHandlesValidAndInvalidInputs(string? raw, bool expectedOk, bool expectedVal)
   {
      var ok = PipelineHttpBindingHelper.TryParseBoolean(raw, out var val);

      await Assert.That(ok).IsEqualTo(expectedOk);
      await Assert.That(val).IsEqualTo(expectedVal);
   }

   [Test]
   [Arguments("0", true, 0d)]
   [Arguments("3.25", true, 3.25d)]
   [Arguments("-0.5", true, -0.5d)]
   [Arguments("1e3", true, 1000d)]
   [Arguments("1,5", false, 0d)]
   [Arguments("NaN", false, 0d)]
   [Arguments("Infinity", false, 0d)]
   [Arguments("-Infinity", false, 0d)]
   [Arguments("abc", false, 0d)]
   [Arguments("", false, 0d)]
   [Arguments(null, false, 0d)]
   public async Task TryParseDoubleUsesInvariantCultureAndRejectsInvalid(string? raw, bool expectedOk, double expectedVal)
   {
      var ok = PipelineHttpBindingHelper.TryParseDouble(raw, out var val);

      await Assert.That(ok).IsEqualTo(expectedOk);

      if (expectedOk)
      {
         await Assert.That(val).IsEqualTo(expectedVal);
      }
   }

   [Test]
   [Arguments("0", true, "0")]
   [Arguments("19.99", true, "19.99")]
   [Arguments("-1234.56", true, "-1234.56")]
   [Arguments("abc", false, "0")]
   [Arguments("", false, "0")]
   [Arguments(null, false, "0")]
   public async Task TryParseDecimalUsesInvariantCultureAndRejectsInvalid(string? raw, bool expectedOk, string expectedDecimalText)
   {
      var ok = PipelineHttpBindingHelper.TryParseDecimal(raw, out var val);

      await Assert.That(ok).IsEqualTo(expectedOk);

      if (expectedOk)
      {
         await Assert.That(val).IsEqualTo(decimal.Parse(expectedDecimalText, CultureInfo.InvariantCulture));
      }
   }

   [Test]
   [Arguments("d3b07384-d113-4ec6-a7f0-123456789abc", true)]
   [Arguments("D3B07384D1134EC6A7F0123456789ABC", true)]
   [Arguments("not-a-guid", false)]
   [Arguments("", false)]
   [Arguments(null, false)]
   public async Task TryParseGuidHandlesFormatsAndInvalidInputs(string? raw, bool expectedOk)
   {
      var ok = PipelineHttpBindingHelper.TryParseGuid(raw, out _);
      await Assert.That(ok).IsEqualTo(expectedOk);
   }

   [Test]
   [Arguments("2026-06-15T12:30:45Z", true)]
   [Arguments("2026-06-15T12:30:45+02:00", true)]
   [Arguments("2026-13-45T99:99:99Z", false)]
   [Arguments("not-a-date", false)]
   [Arguments("", false)]
   [Arguments(null, false)]
   public async Task TryParseDateTimeOffsetHandlesIsoAndInvalidInputs(string? raw, bool expectedOk)
   {
      var ok = PipelineHttpBindingHelper.TryParseDateTimeOffset(raw, out _);
      await Assert.That(ok).IsEqualTo(expectedOk);
   }

   [Test]
   [Arguments("2026-01-31", true)]
   [Arguments("2026-02-30", false)]
   [Arguments("bad", false)]
   [Arguments("", false)]
   [Arguments(null, false)]
   public async Task TryParseDateOnlyHandlesValidAndInvalidDates(string? raw, bool expectedOk)
   {
      var ok = PipelineHttpBindingHelper.TryParseDateOnly(raw, out _);
      await Assert.That(ok).IsEqualTo(expectedOk);
   }

   [Test]
   [Arguments("00:00:00", true)]
   [Arguments("23:59:59", true)]
   [Arguments("25:00:00", false)]
   [Arguments("bad", false)]
   [Arguments("", false)]
   [Arguments(null, false)]
   public async Task TryParseTimeOnlyHandlesValidAndInvalidTimes(string? raw, bool expectedOk)
   {
      var ok = PipelineHttpBindingHelper.TryParseTimeOnly(raw, out _);
      await Assert.That(ok).IsEqualTo(expectedOk);
   }

   [Test]
   [Arguments("Low", true, TestPriority.Low)]
   [Arguments("low", true, TestPriority.Low)]
   [Arguments("HIGH", true, TestPriority.High)]
   [Arguments("1", true, TestPriority.Low)]
   [Arguments("2", true, TestPriority.Normal)]
   [Arguments("3", true, TestPriority.High)]
   [Arguments("0", false, default(TestPriority))]
   [Arguments("999", false, default(TestPriority))]
   [Arguments("-1", false, default(TestPriority))]
   [Arguments("Unknown", false, default(TestPriority))]
   [Arguments("", false, default(TestPriority))]
   [Arguments(null, false, default(TestPriority))]
   public async Task TryParseEnumAcceptsDefinedValuesOnly(string? raw, bool expectedOk, TestPriority expectedVal)
   {
      var ok = PipelineHttpBindingHelper.TryParseEnum<TestPriority>(raw, out var val);

      await Assert.That(ok).IsEqualTo(expectedOk);

      if (expectedOk)
      {
         await Assert.That(val).IsEqualTo(expectedVal);
      }
   }

   [Test]
   [Arguments(PipelineErrorKind.Validation, 400)]
   [Arguments(PipelineErrorKind.Unauthorized, 401)]
   [Arguments(PipelineErrorKind.Forbidden, 403)]
   [Arguments(PipelineErrorKind.NotFound, 404)]
   [Arguments(PipelineErrorKind.Conflict, 409)]
   [Arguments(PipelineErrorKind.RateLimited, 429)]
   [Arguments(PipelineErrorKind.Unavailable, 503)]
   [Arguments(PipelineErrorKind.Unexpected, 500)]
   [Arguments((PipelineErrorKind)99, 500)]
   public async Task MapStatusCodeCoversEveryErrorKindAndFallback(PipelineErrorKind kind, int expectedStatus)
   {
      await Assert.That(PipelineHttpExtensions.MapStatusCode(kind)).IsEqualTo(expectedStatus);
   }

   [Test]
   [MatrixDataSource]
   public async Task AspNetTransportContextCookieSameSiteAndFlagMatrix(
      [Matrix(CookieSameSite.Unspecified, CookieSameSite.None, CookieSameSite.Lax, CookieSameSite.Strict)] CookieSameSite sameSite,
      [Matrix(true, false)] bool secure,
      [Matrix(true, false)] bool httpOnly)
   {
      var http = new DefaultHttpContext();
      var transport = http.ToPipelineTransport();

      var spec = new CookieSpec(TimeSpan.FromMinutes(15), "/p", "example.com", httpOnly, secure, sameSite);

      if (!secure && sameSite == CookieSameSite.None)
      {
         await Assert.That(() => transport.SetCookie("sid", "val", in spec)).Throws<ArgumentException>();
         return;
      }

      transport.SetCookie("sid", "val", in spec);

      var header = http.Response.Headers.SetCookie.ToString();

      await Assert.That(header.Contains("sid=val", StringComparison.Ordinal)).IsTrue();
      await Assert.That(header.Contains("path=/p", StringComparison.OrdinalIgnoreCase)).IsTrue();
      await Assert.That(header.Contains("secure", StringComparison.OrdinalIgnoreCase)).IsEqualTo(secure);
      await Assert.That(header.Contains("httponly", StringComparison.OrdinalIgnoreCase)).IsEqualTo(httpOnly);
   }

   [Test]
   public async Task AspNetTransportUnboundThrowsAndCorrelationFallsBackToTraceIdentifier()
   {
      var http = new DefaultHttpContext { TraceIdentifier = "trace-fallback-1" };
      var transport = http.ToPipelineTransport();

      await Assert.That(transport.CorrelationId).IsEqualTo("trace-fallback-1");
      await Assert.That(transport.TryGetFeature<IStreamPushTransport>(out _)).IsFalse();

      http.Request.Headers["X-Correlation-Id"] = "explicit-corr-9";
      await Assert.That(transport.CorrelationId).IsEqualTo("explicit-corr-9");

      transport.Reset();

      await Assert.That(() => transport.CorrelationId).Throws<InvalidOperationException>();
      await Assert.That(() => transport.RemoteAddress).Throws<InvalidOperationException>();
      await Assert.That(() => transport.InputPipe).Throws<InvalidOperationException>();
      await Assert.That(() => transport.OutputPipe).Throws<InvalidOperationException>();
   }

   [Test]
   [Arguments(200)]
   [Arguments(201)]
   [Arguments(202)]
   [Arguments(204)]
   public async Task WritePipelineUnitResultAsyncSupportsCustomSuccessStatusCodesAndErrorPaths(int statusCode)
   {
      var okHttp = new DefaultHttpContext();
      await okHttp.WritePipelineUnitResultAsync(PipelineUnit.Ok, statusCode);
      await Assert.That(okHttp.Response.StatusCode).IsEqualTo(statusCode);

      var errHttp = new DefaultHttpContext();
      errHttp.Response.Body = new MemoryStream();
      errHttp.Response.Headers.RetryAfter = "99";
      await errHttp.WritePipelineUnitResultAsync(PipelineResult<PipelineUnit>.Fail(PipelineError.RateLimited("rl", "Slow", 15)), statusCode);

      await Assert.That(errHttp.Response.StatusCode).IsEqualTo(429);
      await Assert.That(errHttp.Response.Headers.RetryAfter.ToString()).IsEqualTo("99");
   }

   [Test]
   [Arguments("{\"sku\":\"A\",\"amount\":5}", true, "")]
   [Arguments("null", false, "http.body_required")]
   [Arguments("{bad", false, "http.invalid_json")]
   [Arguments("", false, "http.invalid_json")]
   public async Task TryReadJsonBodyAsyncHandlesValidNullMalformedAndEmptyPayloads(
      string json,
      bool expectedSuccess,
      string expectedErrorCode)
   {
      var http = new DefaultHttpContext();
      http.Request.ContentType = "application/json";
      http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));

      var result = await PipelineHttpBindingHelper.TryReadJsonBodyAsync(
         http,
         AspNetJsonContext.Default.MixedPostOrderCommand,
         CancellationToken.None);

      await Assert.That(result.Success).IsEqualTo(expectedSuccess);

      if (!expectedSuccess)
      {
         await Assert.That(result.Error.Code).IsEqualTo(expectedErrorCode);
      }
   }

   [Test]
   [Arguments(null)]
   [Arguments("text/plain")]
   [Arguments("application/x-www-form-urlencoded")]
   public async Task TryReadJsonBodyAsyncRejectsNonJsonContentTypes(string? contentType)
   {
      var http = new DefaultHttpContext();
      http.Request.ContentType = contentType;
      http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"sku\":\"A\",\"amount\":5}"));

      var result = await PipelineHttpBindingHelper.TryReadJsonBodyAsync(
         http,
         AspNetJsonContext.Default.MixedPostOrderCommand,
         CancellationToken.None);

      await Assert.That(result.Success).IsFalse();
      await Assert.That(result.Error.Code).IsEqualTo("http.json_required");
   }

   [Test]
   public async Task CreateBindingErrorProducesExpectedCodeAndMessage()
   {
      var err = PipelineHttpBindingHelper.CreateBindingError("query", "limit");

      await Assert.That(err.Kind).IsEqualTo(PipelineErrorKind.Validation);
      await Assert.That(err.Code).IsEqualTo("http.invalid_parameter");
      await Assert.That(err.Message.Contains("query", StringComparison.Ordinal)).IsTrue();
      await Assert.That(err.Message.Contains("limit", StringComparison.Ordinal)).IsTrue();
   }
}
