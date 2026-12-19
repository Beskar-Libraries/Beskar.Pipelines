using System.Net;
using System.Net.Http.Json;
using Beskar.Pipelines.AspNetCore.Http;
using Beskar.Pipelines.AspNetCore.Tests.Fixtures;
using Beskar.Pipelines.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Beskar.Pipelines.AspNetCore.Tests.Suites;

public sealed class AspNetDeclarativeEndpointsTests
{
   [Test]
   public async Task GeneratedEndpointsBindRouteQueryHeaderCookieAndStreamSseOverKestrel()
   {
      var builder = WebApplication.CreateSlimBuilder();
      builder.Logging.ClearProviders();
      builder.WebHost.UseUrls("http://127.0.0.1:0");

      builder.Services
         .AddBeskarPipelines()
         .AddGeneratedPipelineHandlers();

      await using var app = builder.Build();
      app.MapGeneratedPipelineEndpoints(AspNetJsonContext.Default);
      await app.StartAsync();

      try
      {
         var address = app.Services
            .GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.First();

         using var client = new HttpClient { BaseAddress = new Uri(address) };
         var id = Guid.NewGuid();

         using var req = new HttpRequestMessage(HttpMethod.Get, $"/bind/{id:D}?count=7&priority=High");
         req.Headers.TryAddWithoutValidation("X-Tenant", "acme");
         req.Headers.TryAddWithoutValidation("Cookie", "theme=obsidian");

         var resp = await client.SendAsync(req);
         var body = await resp.Content.ReadFromJsonAsync(AspNetJsonContext.Default.BindAllParamsResponse);

         await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.OK);
         await Assert.That(body).IsNotNull();
         await Assert.That(body!.Id).IsEqualTo(id);
         await Assert.That(body.Count).IsEqualTo(7);
         await Assert.That(body.Priority).IsEqualTo(TestPriority.High);
         await Assert.That(body.Tenant).IsEqualTo("acme");
         await Assert.That(body.Theme).IsEqualTo("obsidian");

         var badResp = await client.GetAsync("/bind/not-a-guid?count=7&priority=High");
         await Assert.That(badResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

         var sseText = await client.GetStringAsync("/events/3");
         await Assert.That(sseText).IsEqualTo("event: ping\ndata: 1\n\nevent: ping\ndata: 2\n\nevent: ping\ndata: 3\n\n");
      }
      finally
      {
         await app.StopAsync();
      }
   }
}
