using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using Beskar.Pipelines.AspNetCore.Http;
using Beskar.Pipelines.AspNetCore.Tests.Fixtures;
using Beskar.Pipelines.AspNetCore.Transport;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Beskar.Pipelines.AspNetCore.Tests.Suites;

public sealed class AspNetSecurityAndEdgeCaseTests
{
   [Test]
   public async Task PostEndpointHandlesMixedBindingMalformedEmptyNullJsonAndValidationErrors()
   {
      var (app, address) = await StartTestServerAsync();

      try
      {
         using var client = new HttpClient { BaseAddress = new Uri(address) };

         using var validReq = new HttpRequestMessage(HttpMethod.Post, "/orders/t-99?priority=high")
         {
            Content = new StringContent("""{"sku":"BESKAR-1","amount":42.5}""", Encoding.UTF8, "application/json")
         };
         validReq.Headers.TryAddWithoutValidation("X-Client", "web");
         validReq.Headers.TryAddWithoutValidation("Cookie", "pref=compact");

         var validResp = await client.SendAsync(validReq);
         var validBody = await validResp.Content.ReadFromJsonAsync(AspNetJsonContext.Default.MixedPostOrderResponse);

         await Assert.That(validResp.StatusCode).IsEqualTo(HttpStatusCode.Created);
         await Assert.That(validBody).IsNotNull();
         await Assert.That(validBody!.Tenant).IsEqualTo("t-99");
         await Assert.That(validBody.Priority).IsEqualTo(TestPriority.High);
         await Assert.That(validBody.Client).IsEqualTo("web");
         await Assert.That(validBody.Preference).IsEqualTo("compact");
         await Assert.That(validBody.Sku).IsEqualTo("BESKAR-1");
         await Assert.That(validBody.Amount).IsEqualTo(42.5m);

         using var optionalOmittedReq = new HttpRequestMessage(HttpMethod.Post, "/orders/t-1?priority=Low")
         {
            Content = new StringContent("""{"sku":"PLAIN","amount":10}""", Encoding.UTF8, "application/json")
         };
         var optionalResp = await client.SendAsync(optionalOmittedReq);
         var optionalBody = await optionalResp.Content.ReadFromJsonAsync(AspNetJsonContext.Default.MixedPostOrderResponse);

         await Assert.That(optionalResp.StatusCode).IsEqualTo(HttpStatusCode.Created);
         await Assert.That(optionalBody!.Client).IsNull();
         await Assert.That(optionalBody.Preference).IsNull();

         var malformedResp = await client.PostAsync(
            "/orders/t-1?priority=High",
            new StringContent("{invalid-json", Encoding.UTF8, "application/json"));
         await Assert.That(malformedResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
         await Assert.That((await malformedResp.Content.ReadAsStringAsync()).Contains("http.invalid_json", StringComparison.Ordinal)).IsTrue();

         var emptyResp = await client.PostAsync(
            "/orders/t-1?priority=High",
            new StringContent("", Encoding.UTF8, "application/json"));
         await Assert.That(emptyResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

         var nullJsonResp = await client.PostAsync(
            "/orders/t-1?priority=High",
            new StringContent("null", Encoding.UTF8, "application/json"));
         await Assert.That(nullJsonResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
         await Assert.That((await nullJsonResp.Content.ReadAsStringAsync()).Contains("http.body_required", StringComparison.Ordinal)).IsTrue();

         var missingQueryResp = await client.PostAsync(
            "/orders/t-1",
            new StringContent("""{"sku":"X","amount":1}""", Encoding.UTF8, "application/json"));
         await Assert.That(missingQueryResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

         var undefinedEnumResp = await client.PostAsync(
            "/orders/t-1?priority=999",
            new StringContent("""{"sku":"X","amount":1}""", Encoding.UTF8, "application/json"));
         await Assert.That(undefinedEnumResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

         var validationResp = await client.PostAsync(
            "/orders/t-1?priority=Low",
            new StringContent("""{"sku":"X","amount":-5}""", Encoding.UTF8, "application/json"));
         await Assert.That(validationResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
         await Assert.That((await validationResp.Content.ReadAsStringAsync()).Contains("order.amount_invalid", StringComparison.Ordinal)).IsTrue();

         using var oversizedCorrReq = new HttpRequestMessage(HttpMethod.Post, "/orders/t-1?priority=Low")
         {
            Content = new StringContent("""{"sku":"SAFE","amount":5}""", Encoding.UTF8, "application/json")
         };
         oversizedCorrReq.Headers.TryAddWithoutValidation("X-Correlation-Id", new string('z', 200));

         var corrResp = await client.SendAsync(oversizedCorrReq);
         var corrHeader = corrResp.Headers.GetValues("X-Correlation-Id").First();

         await Assert.That(corrResp.StatusCode).IsEqualTo(HttpStatusCode.Created);
         await Assert.That(corrHeader.Length).IsEqualTo(16);
      }
      finally
      {
         await app.StopAsync();
         await app.DisposeAsync();
      }
   }

   [Test]
   public async Task PipeUploadAndDownloadHandleAuthShortCircuitNotFoundAndPostStartFailure()
   {
      var (app, address) = await StartTestServerAsync();

      try
      {
         using var client = new HttpClient { BaseAddress = new Uri(address) };
         var auth = app.Services.GetRequiredService<ITokenAuthenticator>();
         var token = auth.IssueToken(new PipelinePrincipal("u-blob", "Blob", "t1", ["admin"], [], DateTimeOffset.UtcNow.AddHours(1)));

         var payload = new byte[4096];
         Array.Fill(payload, (byte)0xAB);

         var unauthResp = await client.PutAsync("/blobs/a.bin", new ByteArrayContent(payload));
         await Assert.That(unauthResp.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

         using var authPut = new HttpRequestMessage(HttpMethod.Put, "/blobs/a.bin")
         {
            Content = new ByteArrayContent(payload)
         };
         authPut.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");

         var okPut = await client.SendAsync(authPut);
         var uploadedLength = await okPut.Content.ReadFromJsonAsync(AspNetJsonContext.Default.Int64);

         await Assert.That(okPut.StatusCode).IsEqualTo(HttpStatusCode.OK);
         await Assert.That(uploadedLength).IsEqualTo(4096L);

         var notFoundResp = await client.GetAsync("/blobs/missing");
         await Assert.That(notFoundResp.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
         await Assert.That((await notFoundResp.Content.ReadAsStringAsync()).Contains("blob.not_found", StringComparison.Ordinal)).IsTrue();

         var downloadResp = await client.GetAsync("/blobs/report");
         await Assert.That(downloadResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
         await Assert.That(downloadResp.Content.Headers.ContentType?.MediaType).IsEqualTo("application/octet-stream");
         await Assert.That(await downloadResp.Content.ReadAsStringAsync()).IsEqualTo("BLOB:report");

         var midFailResp = await client.GetAsync("/blobs/mid-fail");
         await Assert.That(midFailResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
         await Assert.That(await midFailResp.Content.ReadAsStringAsync()).IsEqualTo("PARTIAL");
      }
      finally
      {
         await app.StopAsync();
         await app.DisposeAsync();
      }
   }

   [Test]
   public async Task SseRejectsNewlineInjectionAndExitsCleanlyOnClientCancellation()
   {
      var http = new DefaultHttpContext();
      http.Response.Body = new MemoryStream();

      await Assert.That(async () =>
         await http.WriteServerSentEventsAsync(YieldForever(), AspNetJsonContext.Default.Int32, "bad\ndata: forged"))
         .Throws<ArgumentException>();

      await Assert.That(async () =>
         await http.WriteServerSentEventsAsync(YieldForever(), AspNetJsonContext.Default.Int32, "bad\revent"))
         .Throws<ArgumentException>();

      using var cts = new CancellationTokenSource();
      cts.Cancel();

      var cancelHttp = new DefaultHttpContext();
      cancelHttp.Response.Body = new MemoryStream();

      await Assert.That(async () =>
         await cancelHttp.WriteServerSentEventsAsync(YieldForever(), AspNetJsonContext.Default.Int32, "tick", cts.Token))
         .Throws<OperationCanceledException>();
   }

   [Test]
   public async Task SseSetsNoStoreAndShieldsPreStreamAndMidStreamExceptions()
   {
      var observer = new RecordingExceptionObserver();
      var services = new ServiceCollection();
      services.AddBeskarPipelines().UseExceptionObserver(observer);
      await using var provider = services.BuildServiceProvider();

      var preFailHttp = new DefaultHttpContext { RequestServices = provider };
      var preFailBody = new MemoryStream();
      preFailHttp.Response.Body = preFailBody;

      await preFailHttp.WriteServerSentEventsAsync(
         ThrowBeforeFirstItem(),
         AspNetJsonContext.Default.Int32,
         "tick",
         pipelineContext: null,
         requestName: "PreFailStream");

      var preFailJson = Encoding.UTF8.GetString(preFailBody.ToArray());

      await Assert.That(preFailHttp.Response.StatusCode).IsEqualTo(500);
      await Assert.That(preFailHttp.Response.ContentType).IsEqualTo("application/json; charset=utf-8");
      await Assert.That(preFailHttp.Response.Headers.CacheControl.ToString()).IsEqualTo("no-cache, no-store");
      await Assert.That(preFailJson.Contains("pipeline.unexpected", StringComparison.Ordinal)).IsTrue();
      await Assert.That(preFailJson.Contains("secret-db-connection", StringComparison.Ordinal)).IsFalse();
      await Assert.That(observer.Recorded.Count).IsEqualTo(1);
      await Assert.That(observer.Recorded[0].RequestName).IsEqualTo("PreFailStream");

      var authFailHttp = new DefaultHttpContext { RequestServices = provider };
      var authFailBody = new MemoryStream();
      authFailHttp.Response.Body = authFailBody;

      await authFailHttp.WriteServerSentEventsAsync(
         ThrowUnauthorizedBeforeFirstItem(),
         AspNetJsonContext.Default.Int32,
         "tick");

      var authFailJson = Encoding.UTF8.GetString(authFailBody.ToArray());

      await Assert.That(authFailHttp.Response.StatusCode).IsEqualTo(401);
      await Assert.That(authFailJson.Contains("auth.unauthorized", StringComparison.Ordinal)).IsTrue();

      var midFailHttp = new DefaultHttpContext { RequestServices = provider };
      var midFailBody = new MemoryStream();
      midFailHttp.Response.Body = midFailBody;

      await midFailHttp.WriteServerSentEventsAsync(
         ThrowAfterFirstItem(),
         AspNetJsonContext.Default.Int32,
         "tick",
         pipelineContext: null,
         requestName: "MidFailStream");

      var midFailText = Encoding.UTF8.GetString(midFailBody.ToArray());

      await Assert.That(midFailText).IsEqualTo("event: tick\ndata: 1\n\n");
      await Assert.That(midFailText.Contains("mid-stream-secret", StringComparison.Ordinal)).IsFalse();
      await Assert.That(observer.Recorded.Count).IsEqualTo(2);
      await Assert.That(observer.Recorded[1].RequestName).IsEqualTo("MidFailStream");
   }

   [Test]
   public async Task StartedResponseNoOpsHeadersCookiesAndErrorWritesWithoutThrowing()
   {
      var features = new FeatureCollection();
      features.Set<IHttpRequestFeature>(new HttpRequestFeature());
      features.Set<IHttpResponseFeature>(new StartedHttpResponseFeature());

      var http = new DefaultHttpContext(features);
      var transport = http.ToPipelineTransport();

      transport.SetResponseMetadata("X-Late", "ignored");
      transport.SetContentType("text/plain");
      transport.SetCookie("late", "val");
      transport.DeleteCookie("late");

      await http.WritePipelineErrorAsync(PipelineError.Conflict("late.err", "Late"));
      await http.WritePipelineResultAsync(PipelineResult<int>.Ok(1), AspNetJsonContext.Default.Int32);
      await http.WritePipelineUnitResultAsync(PipelineUnit.Ok);

      await Assert.That(http.Response.Headers.ContainsKey("X-Late")).IsFalse();
      await Assert.That(http.Response.Headers.SetCookie.Count).IsEqualTo(0);
   }

   [Test]
   public async Task AspNetTransportPoolHandles64WayConcurrencyWithoutCrossTalk()
   {
      var pool = new AspNetTransportPool(maxSize: 8);

      await Parallel.ForEachAsync(Enumerable.Range(0, 64), async (i, _) =>
      {
         await Task.Yield();
         var http = new DefaultHttpContext();
         var expected = string.Create(CultureInfo.InvariantCulture, $"hdr-{i}");
         http.Request.Headers["X-Id"] = expected;

         using var lease = pool.Rent(http);

         if (!lease.Transport.TryGetMetadata("X-Id", out var actual) || actual != expected)
         {
            throw new InvalidOperationException($"Pool bleed detected for {i}: got '{actual}'");
         }

         lease.Transport.SetResponseMetadata("X-Echo", expected);

         if (http.Response.Headers["X-Echo"].ToString() != expected)
         {
            throw new InvalidOperationException($"Response header mismatch for {i}");
         }
      });
   }

   [Test]
   public async Task BindingHelperHandlesEdgeScalarsMultiHeadersAndUnregisteredJsonTypeInfo()
   {
      var http = new DefaultHttpContext();
      http.Request.RouteValues["id"] = 42;
      http.Request.QueryString = new QueryString("?q=hello");
      http.Request.Headers["X-Multi"] = new StringValues(["a", "b"]);
      http.Request.Headers.Cookie = "c1=v1";

      await Assert.That(PipelineHttpBindingHelper.TryGetRouteString(http, "id", out var r) && r == "42").IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryGetRouteString(http, "missing", out _)).IsFalse();
      await Assert.That(PipelineHttpBindingHelper.TryGetQueryString(http, "q", out var q) && q == "hello").IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryGetHeaderString(http, "X-Multi", out var h) && h == "a,b").IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryGetCookieString(http, "c1", out var c) && c == "v1").IsTrue();

      await Assert.That(PipelineHttpBindingHelper.TryParseInt32("-99", out var neg) && neg == -99).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseInt64("-9999999999", out var negL) && negL == -9999999999L).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseDecimal("-12.34", out var dec) && dec == -12.34m).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseEnum<TestPriority>("high", out var p) && p == TestPriority.High).IsTrue();
      await Assert.That(PipelineHttpBindingHelper.TryParseGuid(null, out _)).IsFalse();
      await Assert.That(PipelineHttpBindingHelper.TryParseDateOnly("", out _)).IsFalse();
      await Assert.That(PipelineHttpBindingHelper.TryParseTimeOnly("99:99", out _)).IsFalse();

      await Assert.That(() => PipelineHttpBindingHelper.GetRequiredTypeInfo<DateOnly>(AspNetJsonContext.Default))
         .Throws<InvalidOperationException>();

      var badReqHttp = new DefaultHttpContext();
      badReqHttp.Request.ContentType = "application/json";
      badReqHttp.Request.Body = new ThrowingBodyStream(new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge));

      var badReqResult = await PipelineHttpBindingHelper.TryReadJsonBodyAsync(badReqHttp, AspNetJsonContext.Default.Int32, CancellationToken.None);
      await Assert.That(badReqResult.Success).IsFalse();
      await Assert.That(badReqResult.Error.Kind).IsEqualTo(PipelineErrorKind.Validation);
      await Assert.That(badReqResult.Error.Code).IsEqualTo("http.invalid_body");

      var ioErrHttp = new DefaultHttpContext();
      ioErrHttp.Request.ContentType = "application/json";
      ioErrHttp.Request.Body = new ThrowingBodyStream(new IOException("Connection reset."));

      var ioErrResult = await PipelineHttpBindingHelper.TryReadJsonBodyAsync(ioErrHttp, AspNetJsonContext.Default.Int32, CancellationToken.None);
      await Assert.That(ioErrResult.Success).IsFalse();
      await Assert.That(ioErrResult.Error.Kind).IsEqualTo(PipelineErrorKind.Validation);
      await Assert.That(ioErrResult.Error.Code).IsEqualTo("http.invalid_body");
   }

   [Test]
   public async Task CookieCsrfAndHostCookieDeletionEnforceSecurityAttributesOverKestrel()
   {
      var (app, address) = await StartTestServerAsync();

      try
      {
         using var client = new HttpClient { BaseAddress = new Uri(address) };
         var auth = app.Services.GetRequiredService<ITokenAuthenticator>();
         var token = auth.IssueToken(new PipelinePrincipal("u-csrf", "Csrf", "t1", ["admin"], [], DateTimeOffset.UtcNow.AddHours(1)));

         using var crossSitePut = new HttpRequestMessage(HttpMethod.Put, "/blobs/csrf.bin")
         {
            Content = new ByteArrayContent([1, 2, 3])
         };
         crossSitePut.Headers.TryAddWithoutValidation("Cookie", $"beskar_sid={token}");
         crossSitePut.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "cross-site");
         crossSitePut.Headers.TryAddWithoutValidation("Origin", "https://attacker.example");

         var crossResp = await client.SendAsync(crossSitePut);
         await Assert.That(crossResp.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
         await Assert.That((await crossResp.Content.ReadAsStringAsync()).Contains("auth.csrf_rejected", StringComparison.Ordinal)).IsTrue();

         using var sameOriginPut = new HttpRequestMessage(HttpMethod.Put, "/blobs/csrf.bin")
         {
            Content = new ByteArrayContent([1, 2, 3])
         };
         sameOriginPut.Headers.TryAddWithoutValidation("Cookie", $"beskar_sid={token}");
         sameOriginPut.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");

         var okResp = await client.SendAsync(sameOriginPut);
         await Assert.That(okResp.StatusCode).IsEqualTo(HttpStatusCode.OK);

         var http = new DefaultHttpContext();
         var transport = http.ToPipelineTransport();

         await Assert.That(() => transport.SetCookie("sid", "v", new CookieSpec(Secure: false, SameSite: Contracts.Enums.CookieSameSite.None)))
            .Throws<ArgumentException>();

         transport.DeleteCookie("__Host-sid");
         var setCookie = http.Response.Headers.SetCookie.ToString();
         await Assert.That(setCookie.Contains("secure", StringComparison.OrdinalIgnoreCase)).IsTrue();
      }
      finally
      {
         await app.StopAsync();
         await app.DisposeAsync();
      }
   }

   private static async Task<(WebApplication App, string Address)> StartTestServerAsync()
   {
      var builder = WebApplication.CreateSlimBuilder();
      builder.Logging.ClearProviders();
      builder.WebHost.UseUrls("http://127.0.0.1:0");

      builder.Services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "aspnet-test-signing-key-32bytes!")
         .AddGeneratedPipelineHandlers();

      var app = builder.Build();
      app.MapGeneratedPipelineEndpoints(AspNetJsonContext.Default);
      await app.StartAsync();

      var address = app.Services
         .GetRequiredService<IServer>()
         .Features.Get<IServerAddressesFeature>()!
         .Addresses.First();

      return (app, address);
   }

   private static async IAsyncEnumerable<int> YieldForever([EnumeratorCancellation] CancellationToken ct = default)
   {
      var i = 0;

      while (true)
      {
         ct.ThrowIfCancellationRequested();
         yield return ++i;
         await Task.Yield();
      }
   }

   private static async IAsyncEnumerable<int> ThrowBeforeFirstItem()
   {
      await Task.Yield();
      throw new InvalidOperationException("secret-db-connection");
#pragma warning disable CS0162
      yield break;
#pragma warning restore CS0162
   }

   private static async IAsyncEnumerable<int> ThrowUnauthorizedBeforeFirstItem()
   {
      await Task.Yield();
      throw new PipelineAuthorizationException(PipelineError.Unauthorized("auth.unauthorized", "Unauthorized."));
#pragma warning disable CS0162
      yield break;
#pragma warning restore CS0162
   }

   private static async IAsyncEnumerable<int> ThrowAfterFirstItem()
   {
      yield return 1;
      await Task.Yield();
      throw new InvalidOperationException("mid-stream-secret");
   }
}
