using System.Text;
using Beskar.Pipelines.AspNetCore.Http;
using Beskar.Pipelines.AspNetCore.Tests.Fixtures;
using Beskar.Pipelines.AspNetCore.Transport;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.AspNetCore.Tests.Suites;

public sealed class AspNetBatch3HardeningTests
{
   [Test]
   public async Task AspNetTransportLeasePreventsAbaPoolCorruptionOnStaleDispose()
   {
      var pool = new AspNetTransportPool(maxSize: 1);
      var httpA = new DefaultHttpContext();
      httpA.Request.Method = "GET";

      var httpB = new DefaultHttpContext();
      httpB.Request.Method = "POST";

      var leaseA = pool.Rent(httpA);
      var staleCopyA = leaseA;
      var transportInstance = leaseA.Transport;

      await Assert.That(leaseA.Transport.HttpMethod).IsEqualTo("GET");

      leaseA.Dispose();

      using var leaseB = pool.Rent(httpB);

      await Assert.That(ReferenceEquals(leaseB.Transport, transportInstance)).IsTrue();
      await Assert.That(leaseB.Transport.HttpMethod).IsEqualTo("POST");

      staleCopyA.Dispose();

      await Assert.That(leaseB.Transport.HttpMethod).IsEqualTo("POST");
   }

   [Test]
   public async Task TryParseDecimalRejectsThousandsCommasAndTryParseEnumResetsValueOnUndefinedInteger()
   {
      await Assert.That(PipelineHttpBindingHelper.TryParseDecimal("1,50", out _)).IsFalse();
      await Assert.That(PipelineHttpBindingHelper.TryParseDecimal("1,000.00", out _)).IsFalse();
      await Assert.That(PipelineHttpBindingHelper.TryParseDecimal(" -12.34 ", out var dec)).IsTrue();
      await Assert.That(dec).IsEqualTo(-12.34m);

      var okUndefined = PipelineHttpBindingHelper.TryParseEnum<TestPriority>("999", out var parsed);

      await Assert.That(okUndefined).IsFalse();
      await Assert.That(parsed).IsEqualTo(default(TestPriority));
   }

   [Test]
   [Arguments(StatusCodes.Status204NoContent)]
   [Arguments(StatusCodes.Status205ResetContent)]
   [Arguments(StatusCodes.Status304NotModified)]
   public async Task WritePipelineResultAsyncOmitsBodyForBodylessStatusCodes(int statusCode)
   {
      var http = new DefaultHttpContext();
      using var body = new MemoryStream();
      http.Response.Body = body;

      await http.WritePipelineResultAsync(
         PipelineResult<int>.Ok(42),
         AspNetJsonContext.Default.Int32,
         statusCode);

      await Assert.That(http.Response.StatusCode).IsEqualTo(statusCode);
      await Assert.That(body.Length).IsEqualTo(0L);
      await Assert.That(http.Response.ContentType).IsNull();
   }

   [Test]
   public async Task WritePipelineErrorAsyncRestrictsRetryAfterTo429And503()
   {
      var badReqHttp = new DefaultHttpContext();
      using var badReqBody = new MemoryStream();
      badReqHttp.Response.Body = badReqBody;

      await badReqHttp.WritePipelineErrorAsync(new PipelineError(PipelineErrorKind.Validation, "v", "bad", RetryAfterSeconds: 30));

      await Assert.That(badReqHttp.Response.StatusCode).IsEqualTo(StatusCodes.Status400BadRequest);
      await Assert.That(badReqHttp.Response.Headers.ContainsKey("Retry-After")).IsFalse();

      var unavailableHttp = new DefaultHttpContext();
      using var unavailBody = new MemoryStream();
      unavailableHttp.Response.Body = unavailBody;

      await unavailableHttp.WritePipelineErrorAsync(new PipelineError(PipelineErrorKind.Unavailable, "u", "busy", RetryAfterSeconds: 15));

      await Assert.That(unavailableHttp.Response.StatusCode).IsEqualTo(StatusCodes.Status503ServiceUnavailable);
      await Assert.That(unavailableHttp.Response.Headers.RetryAfter.ToString()).IsEqualTo("15");
   }

   [Test]
   public async Task WriteServerSentEventsAsyncForcesSingleLineFramesRejectsNullCharAndShieldsObserver()
   {
      var http = new DefaultHttpContext();
      using var body = new MemoryStream();
      http.Response.Body = body;

      await http.WriteServerSentEventsAsync(
         SingleItemAsync(new MixedPostOrderResponse("t-1", TestPriority.High, "cli", "pref", "sku-1", 3.5m)),
         IndentedAspNetJsonContext.Default.MixedPostOrderResponse,
         eventName: "order");

      var text = Encoding.UTF8.GetString(body.ToArray());
      var dataStart = text.IndexOf("data: ", StringComparison.Ordinal);
      var frameEnd = text.IndexOf("\n\n", StringComparison.Ordinal);

      await Assert.That(dataStart).IsGreaterThan(-1);
      await Assert.That(frameEnd).IsGreaterThan(dataStart);

      var dataPayload = text[(dataStart + 6)..frameEnd];
      await Assert.That(dataPayload.Contains('\n')).IsFalse();
      await Assert.That(dataPayload.Contains('\r')).IsFalse();

      var badEventHttp = new DefaultHttpContext();
      await Assert.That(async () => await badEventHttp.WriteServerSentEventsAsync(
         SingleItemAsync(new MixedPostOrderResponse("t", TestPriority.Low, null, null, "s", 1m)),
         IndentedAspNetJsonContext.Default.MixedPostOrderResponse,
         eventName: "bad\0evt"))
         .Throws<ArgumentException>();

      var observer = new ThrowingSseExceptionObserver();
      var services = new ServiceCollection();
      services.AddSingleton<IPipelineExceptionObserver>(observer);
      await using var provider = services.BuildServiceProvider();

      var failHttp = new DefaultHttpContext { RequestServices = provider };
      using var failBody = new MemoryStream();
      failHttp.Response.Body = failBody;

      await failHttp.WriteServerSentEventsAsync(
         ImmediateFailStreamAsync(),
         AspNetJsonContext.Default.Int32,
         eventName: "fail",
         pipelineContext: null,
         requestName: "FailStream");

      await Assert.That(observer.Calls).IsEqualTo(1);
      await Assert.That(failHttp.Response.StatusCode).IsEqualTo(StatusCodes.Status500InternalServerError);
   }

   [Test]
   public async Task AspNetTransportContextValidatesHeadersHandlesEmptyFileContentTypeAndChecksBoundHttp()
   {
      var http = new DefaultHttpContext();
      var transport = new AspNetTransportContext(http);

      await Assert.That(() => transport.SetResponseMetadata("X-Bad\r\n", "ok")).Throws<ArgumentException>();
      await Assert.That(() => transport.SetResponseMetadata("X-Ok", "bad\r\nvalue")).Throws<ArgumentException>();
      await Assert.That(() => transport.SetContentType("text/plain\r\nEvil: 1")).Throws<ArgumentException>();
      await Assert.That(() => transport.DeleteCookie("__Host-sid", path: "/sub")).Throws<ArgumentException>();

      var formFile = new FormFile(Stream.Null, 0, 0, "file", "empty.bin")
      {
         Headers = new HeaderDictionary(),
         ContentType = string.Empty
      };
      var files = new FormFileCollection { formFile };
      var form = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>(), files);
      transport.BindForm(form);

      await Assert.That(transport.Files.Count).IsEqualTo(1);
      await Assert.That(transport.Files[0].ContentType).IsEqualTo("application/octet-stream");

      transport.Reset();

      await Assert.That(() => transport.BindForm(form)).Throws<InvalidOperationException>();
   }

   [Test]
   public async Task TryReadJsonBodyPropagatesIoExceptionWhenCancellationRequested()
   {
      using var cts = new CancellationTokenSource();
      cts.Cancel();

      var http = new DefaultHttpContext();
      http.Request.ContentType = "application/json";
      http.Request.Body = new ThrowingBodyStream(new IOException("Client aborted."));

      await Assert.That(async () =>
         await PipelineHttpBindingHelper.TryReadJsonBodyAsync(http, AspNetJsonContext.Default.Int32, cts.Token))
         .Throws<IOException>();
   }

   private static async IAsyncEnumerable<T> SingleItemAsync<T>(T item)
   {
      yield return item;
      await Task.CompletedTask;
   }

   private static async IAsyncEnumerable<int> ImmediateFailStreamAsync()
   {
      await Task.CompletedTask;
      throw new InvalidOperationException("stream-boom");
#pragma warning disable CS0162
      yield break;
#pragma warning restore CS0162
   }
}
