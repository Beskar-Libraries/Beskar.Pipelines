using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Beskar.Pipelines.AspNetCore.Http;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Example.AspNetCore.Domain;
using Beskar.Pipelines.Example.AspNetCore.Requests;
using Beskar.Pipelines.Example.AspNetCore.Serialization;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

var isSelfTest = args.Any(static a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase));

var builder = WebApplication.CreateSlimBuilder(args);

if (isSelfTest)
{
   builder.Logging.ClearProviders();
   builder.WebHost.UseUrls("http://127.0.0.1:0");
}

builder.Services.AddSingleton<InMemoryArtifactStore>();

builder.Services
   .AddBeskarPipelines()
   .UseHmacAuthentication(auth =>
   {
      auth.SecretKey = "beskar-aspnet-example-signing-key-32b!";
      auth.CookieName = "beskar_sid";
   })
   .UseLocalization(lang =>
   {
      lang.DefaultLanguage = "en";
      lang.SupportedLanguages = ["en", "de", "es"];
   })
   .AddGeneratedPipelineHandlers();

await using var app = builder.Build();
app.MapGeneratedPipelineEndpoints(ExampleJsonContext.Default);

if (!isSelfTest)
{
   await app.RunAsync();
   return;
}

await app.StartAsync();

try
{
   var address = app.Services
      .GetRequiredService<IServer>()
      .Features.Get<IServerAddressesFeature>()!
      .Addresses.First();

   Console.WriteLine("=== Beskar.Pipelines ASP.NET Core Live Kestrel Walkthrough ===");
   Console.WriteLine($"    Server listening at {address}");
   Console.WriteLine();

   var cookies = new CookieContainer();
   using var handler = new HttpClientHandler { CookieContainer = cookies };
   using var client = new HttpClient(handler) { BaseAddress = new Uri(address) };

   using var pingResp = await client.GetAsync("/api/ping");
   Console.WriteLine($"[1] GET /api/ping -> {(int)pingResp.StatusCode} {await pingResp.Content.ReadAsStringAsync()}");

   using var unauthReq = new HttpRequestMessage(HttpMethod.Get, "/api/profile");
   unauthReq.Headers.TryAddWithoutValidation("Accept-Language", "de-DE");
   using var unauthResp = await client.SendAsync(unauthReq);
   Console.WriteLine($"[2] GET /api/profile (de-DE, anon) -> {(int)unauthResp.StatusCode} {await unauthResp.Content.ReadAsStringAsync()}");

   using var loginResp = await client.PostAsJsonAsync("/api/auth/login", new LoginCommand("din", "beskar-pass"), ExampleJsonContext.Default.LoginCommand);
   var serverTiming = loginResp.Headers.TryGetValues("Server-Timing", out var stVals) ? string.Join(",", stVals) : "none";
   Console.WriteLine($"[3] POST /api/auth/login -> {(int)loginResp.StatusCode} (Server-Timing={serverTiming})");

   using var profileReq = new HttpRequestMessage(HttpMethod.Get, "/api/profile?includeRoles=true");
   profileReq.Headers.TryAddWithoutValidation("X-Client-App", "beskar-cli");
   using var profileResp = await client.SendAsync(profileReq);
   Console.WriteLine($"[4] GET /api/profile (cookie auth + query/header binding) -> {(int)profileResp.StatusCode} {await profileResp.Content.ReadAsStringAsync()}");

   using var orderReq1 = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
   {
      Content = JsonContent.Create(new CreateOrderCommand("BESKAR-ARMOR", 2), ExampleJsonContext.Default.CreateOrderCommand)
   };

   orderReq1.Headers.TryAddWithoutValidation("Idempotency-Key", "http-idem-1");
   using var orderResp1 = await client.SendAsync(orderReq1);
   Console.WriteLine($"[5] POST /api/orders -> {(int)orderResp1.StatusCode} {await orderResp1.Content.ReadAsStringAsync()}");

   using var orderReq2 = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
   {
      Content = JsonContent.Create(new CreateOrderCommand("BESKAR-ARMOR", 2), ExampleJsonContext.Default.CreateOrderCommand)
   };

   orderReq2.Headers.TryAddWithoutValidation("Idempotency-Key", "http-idem-1");
   using var orderResp2 = await client.SendAsync(orderReq2);
   var replayed = orderResp2.Headers.TryGetValues("X-Idempotent-Replay", out var rep) ? string.Join(",", rep) : "false";
   Console.WriteLine($"[6] POST /api/orders (replay) -> {(int)orderResp2.StatusCode} X-Idempotent-Replay={replayed} {await orderResp2.Content.ReadAsStringAsync()}");

   var payload = Encoding.UTF8.GetBytes("Streaming Kestrel PipeReader -> PipeWriter binary roundtrip!");
   using var uploadContent = new ByteArrayContent(payload);
   using var uploadResp = await client.PutAsync("/api/artifacts/blueprint.bin", uploadContent);
   Console.WriteLine($"[7] PUT /api/artifacts/blueprint.bin -> {(int)uploadResp.StatusCode} {await uploadResp.Content.ReadAsStringAsync()}");

   var downloadBytes = await client.GetByteArrayAsync("/api/artifacts/blueprint.bin");
   Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[8] GET /api/artifacts/blueprint.bin -> {downloadBytes.Length} bytes, exactMatch={downloadBytes.AsSpan().SequenceEqual(payload)}"));

   var sseBody = await client.GetStringAsync("/api/ticks/3");
   Console.WriteLine($"[9] GET /api/ticks/3 (SSE) -> {sseBody.Replace("\n", " | ", StringComparison.Ordinal).Trim()}");

   using var logoutResp = await client.PostAsync("/api/auth/logout", content: null);
   Console.WriteLine($"[10] POST /api/auth/logout -> {(int)logoutResp.StatusCode}");

   using var postLogout = await client.GetAsync("/api/profile");
   Console.WriteLine($"[11] GET /api/profile (after logout) -> {(int)postLogout.StatusCode}");
}
finally
{
   await app.StopAsync();
}
