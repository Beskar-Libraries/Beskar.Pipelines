using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Beskar.Pipelines.AspNetCore.Http;
using Beskar.Pipelines.AspNetCore.Tests.Fixtures;
using Beskar.Pipelines.AspNetCore.Transport;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Beskar.Pipelines.AspNetCore.Tests.Suites;

public sealed class AspNetFormsAndAuthorizedSseTests
{
   [Test]
   public async Task AuthorizedSseEndpointReturns401And403JsonBeforeStreamingAndStreamsForAdmin()
   {
      var (app, address) = await StartTestServerAsync();

      try
      {
         using var client = new HttpClient { BaseAddress = new Uri(address) };
         var auth = app.Services.GetRequiredService<ITokenAuthenticator>();

         var unauthBadParamResp = await client.GetAsync("/secure-events/not-an-int");
         await Assert.That(unauthBadParamResp.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

         var unauthResp = await client.GetAsync("/secure-events/2");
         await Assert.That(unauthResp.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
         await Assert.That(unauthResp.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json");

         var memberToken = auth.IssueToken(new PipelinePrincipal("u-mem", "M", "t1", ["member"], [], DateTimeOffset.UtcNow.AddHours(1)));
         using var memberBadParamReq = new HttpRequestMessage(HttpMethod.Get, "/secure-events/not-an-int");
         memberBadParamReq.Headers.TryAddWithoutValidation("Authorization", $"Bearer {memberToken}");

         var memberBadParamResp = await client.SendAsync(memberBadParamReq);
         await Assert.That(memberBadParamResp.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);

         using var memberReq = new HttpRequestMessage(HttpMethod.Get, "/secure-events/2");
         memberReq.Headers.TryAddWithoutValidation("Authorization", $"Bearer {memberToken}");

         var forbiddenResp = await client.SendAsync(memberReq);
         await Assert.That(forbiddenResp.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
         await Assert.That(forbiddenResp.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json");

         var adminToken = auth.IssueToken(new PipelinePrincipal("u-adm", "A", "t1", ["admin"], [], DateTimeOffset.UtcNow.AddHours(1)));
         using var adminBadParamReq = new HttpRequestMessage(HttpMethod.Get, "/secure-events/not-an-int");
         adminBadParamReq.Headers.TryAddWithoutValidation("Authorization", $"Bearer {adminToken}");

         var adminBadParamResp = await client.SendAsync(adminBadParamReq);
         await Assert.That(adminBadParamResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
         using var adminReq = new HttpRequestMessage(HttpMethod.Get, "/secure-events/2");
         adminReq.Headers.TryAddWithoutValidation("Authorization", $"Bearer {adminToken}");

         var okResp = await client.SendAsync(adminReq);
         var body = await okResp.Content.ReadAsStringAsync();

         await Assert.That(okResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
         await Assert.That(okResp.Content.Headers.ContentType?.MediaType).IsEqualTo("text/event-stream");
         await Assert.That(body).IsEqualTo("event: sec\ndata: \"u-adm:1\"\n\nevent: sec\ndata: \"u-adm:2\"\n\n");
      }
      finally
      {
         await app.StopAsync();
         await app.DisposeAsync();
      }
   }

   [Test]
   public async Task FormEndpointsBindUrlEncodedMultipartFilesAndRejectInvalidContentTypeOrParams()
   {
      var (app, address) = await StartTestServerAsync();

      try
      {
         using var client = new HttpClient { BaseAddress = new Uri(address) };

         var urlEncoded = new FormUrlEncodedContent(new Dictionary<string, string>
         {
            ["name"] = "Din Djarin",
            ["age"] = "35",
            ["priority"] = "High",
            ["bio"] = "Mandalorian"
         });

         var urlResp = await client.PostAsync("/forms/profile/acme", urlEncoded);
         var urlBody = await urlResp.Content.ReadFromJsonAsync(AspNetJsonContext.Default.SubmitProfileFormResponse);

         await Assert.That(urlResp.StatusCode).IsEqualTo(HttpStatusCode.Created);
         await Assert.That(urlBody).IsNotNull();
         await Assert.That(urlBody!.Tenant).IsEqualTo("acme");
         await Assert.That(urlBody.Name).IsEqualTo("Din Djarin");
         await Assert.That(urlBody.Age).IsEqualTo(35);
         await Assert.That(urlBody.Priority).IsEqualTo(TestPriority.High);
         await Assert.That(urlBody.Bio).IsEqualTo("Mandalorian");
         await Assert.That(urlBody.FileCount).IsEqualTo(0);

         using var multipart = new MultipartFormDataContent();
         multipart.Add(new StringContent("Grogu"), "name");
         multipart.Add(new StringContent("50"), "age");
         multipart.Add(new StringContent("Low"), "priority");

         var file1 = new ByteArrayContent(Encoding.UTF8.GetBytes("beskar-ingot-data"));
         file1.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
         multipart.Add(file1, "doc", "note.txt");

         var file2 = new ByteArrayContent(new byte[128]);
         file2.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
         multipart.Add(file2, "avatar", "avatar.bin");

         var mpResp = await client.PostAsync("/forms/profile/clan", multipart);
         var mpBody = await mpResp.Content.ReadFromJsonAsync(AspNetJsonContext.Default.SubmitProfileFormResponse);

         await Assert.That(mpResp.StatusCode).IsEqualTo(HttpStatusCode.Created);
         await Assert.That(mpBody!.Tenant).IsEqualTo("clan");
         await Assert.That(mpBody.Name).IsEqualTo("Grogu");
         await Assert.That(mpBody.Age).IsEqualTo(50);
         await Assert.That(mpBody.Priority).IsEqualTo(TestPriority.Low);
         await Assert.That(mpBody.Bio).IsNull();
         await Assert.That(mpBody.FileCount).IsEqualTo(2);
         await Assert.That(mpBody.FirstFileContent).IsEqualTo("beskar-ingot-data");

         var wrongContentResp = await client.PostAsync(
            "/forms/profile/acme",
            new StringContent("""{"name":"Din","age":35}""", Encoding.UTF8, "application/json"));

         await Assert.That(wrongContentResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
         await Assert.That((await wrongContentResp.Content.ReadAsStringAsync()).Contains("http.form_required", StringComparison.Ordinal)).IsTrue();

         var badIntResp = await client.PostAsync(
            "/forms/profile/acme",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
               ["name"] = "Din",
               ["age"] = "not-an-int",
               ["priority"] = "High"
            }));

         await Assert.That(badIntResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
         await Assert.That((await badIntResp.Content.ReadAsStringAsync()).Contains("http.invalid_parameter", StringComparison.Ordinal)).IsTrue();

         using var filesOnly = new MultipartFormDataContent();
         filesOnly.Add(new ByteArrayContent(new byte[300]), "f1", "a.bin");
         filesOnly.Add(new ByteArrayContent(new byte[200]), "f2", "b.bin");

         var filesResp = await client.PostAsync("/forms/files", filesOnly);
         var totalBytes = await filesResp.Content.ReadFromJsonAsync(AspNetJsonContext.Default.Int64);

         await Assert.That(filesResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
         await Assert.That(totalBytes).IsEqualTo(500L);
      }
      finally
      {
         await app.StopAsync();
         await app.DisposeAsync();
      }
   }

   [Test]
   public async Task AspNetTransportContextResetsBoundFormStateWhenReturnedToPool()
   {
      var pool = new AspNetTransportPool(maxSize: 2);
      var http1 = new DefaultHttpContext();
      var form = new FormCollection(new Dictionary<string, StringValues>
      {
         ["field"] = new StringValues(["a", "b"])
      });

      using (var lease1 = pool.Rent(http1))
      {
         await Assert.That(lease1.Transport.TryGetFeature<IFormTransport>(out _)).IsFalse();

         lease1.Transport.BindForm(form);

         await Assert.That(lease1.Transport.TryGetFeature<IFormTransport>(out var bound)).IsTrue();
         await Assert.That(bound!.TryGetFormField("field", out var val) && val == "a,b").IsTrue();
         await Assert.That(bound.Files.Count).IsEqualTo(0);
      }

      var http2 = new DefaultHttpContext();

      using (var lease2 = pool.Rent(http2))
      {
         await Assert.That(lease2.Transport.TryGetFeature<IFormTransport>(out _)).IsFalse();
      }
   }

   private static async Task<(WebApplication App, string Address)> StartTestServerAsync()
   {
      var builder = WebApplication.CreateSlimBuilder();
      builder.Logging.ClearProviders();
      builder.WebHost.UseUrls("http://127.0.0.1:0");

      builder.Services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "aspnet-forms-sse-secret-32bytes!")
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
}
