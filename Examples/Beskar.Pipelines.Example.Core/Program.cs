using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using Beskar.Pipelines;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Example.Core.Requests;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

Console.WriteLine("=== Beskar.Pipelines Core Example (Zero ASP.NET Core) ===");
Console.WriteLine();

var services = new ServiceCollection();

services
   .AddBeskarPipelines()
   .UseHmacAuthentication(auth =>
   {
      auth.SecretKey = "beskar-core-example-signing-key-32bytes!";
      auth.CookieName = "beskar_sid";
   })
   .UseLocalization(lang =>
   {
      lang.DefaultLanguage = "en";
      lang.SupportedLanguages = ["en", "de", "es"];
   })
   .AddGeneratedPipelineHandlers();

await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
{
   ValidateOnBuild = true,
   ValidateScopes = true
});

await using var scope = provider.CreateAsyncScope();
var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

Console.WriteLine("[1] Raw pipeline ping (zero auth/rate-limit overhead):");
var ping = await dispatcher.SendAsync(new HealthPingQuery(), new InMemoryTransportContext());
Console.WriteLine($"    Result: {ping.Value}");

Console.WriteLine();
Console.WriteLine("[2] Unauthorized request in German (Accept-Language: de-DE):");
var anonTransport = new InMemoryTransportContext().WithMetadata("Accept-Language", "de-DE");
var unauth = await dispatcher.SendAsync(new GetProfileQuery(), anonTransport);
Console.WriteLine($"    Error ({unauth.Error.Kind}): {unauth.Error.Message}");

Console.WriteLine();
Console.WriteLine("[3] Login via HMAC-SHA256 -> issues signed token + HttpOnly cookie:");
var loginTransport = new InMemoryTransportContext().WithMetadata("Accept-Language", "de");
var login = await dispatcher.SendAsync(new LoginCommand("din", "beskar-pass"), loginTransport);
var sessionCookie = loginTransport.ResponseCookies[0].Value;
Console.WriteLine($"    Logged in as {login.Value!.DisplayName} (lang={login.Value.Language}), cookie issued={sessionCookie.Length} chars");

Console.WriteLine();
Console.WriteLine("[4] Response caching on GetProfileQuery (second call hits cache -> same FetchCount):");
var profileTransport1 = CreateAuthedTransport(sessionCookie, "en");
var profile1 = await dispatcher.SendAsync(new GetProfileQuery(), profileTransport1);
var profileTransport2 = CreateAuthedTransport(sessionCookie, "en");
var profile2 = await dispatcher.SendAsync(new GetProfileQuery(), profileTransport2);
Console.WriteLine($"    Call 1 FetchCount={profile1.Value!.FetchCount}, Call 2 FetchCount={profile2.Value!.FetchCount} (X-Cache={profileTransport2.ResponseMetadata.GetValueOrDefault("X-Cache")})");

Console.WriteLine();
Console.WriteLine("[5] Idempotent order creation + parallel local domain events + rate limiting:");
var orderTransport1 = CreateAuthedTransport(sessionCookie, "en").WithMetadata("Idempotency-Key", "order-key-1");
var order1 = await dispatcher.SendAsync(new PlaceOrderCommand("BESKAR-INGOT", 3), orderTransport1);
Console.WriteLine($"    First  call -> {order1.Value!.OrderId}");

var orderTransportReplay = CreateAuthedTransport(sessionCookie, "en").WithMetadata("Idempotency-Key", "order-key-1");
var orderReplay = await dispatcher.SendAsync(new PlaceOrderCommand("BESKAR-INGOT", 3), orderTransportReplay);
Console.WriteLine($"    Replay call -> {orderReplay.Value!.OrderId} (X-Idempotent-Replay={orderTransportReplay.ResponseMetadata.GetValueOrDefault("X-Idempotent-Replay")})");

var orderTransport2 = CreateAuthedTransport(sessionCookie, "es").WithMetadata("Idempotency-Key", "order-key-2");
var order2 = await dispatcher.SendAsync(new PlaceOrderCommand("DARKSABER", 1), orderTransport2);
Console.WriteLine($"    Third  call (rate limited, es) -> {order2.Error.Kind}: {order2.Error.Message}");

Console.WriteLine();
Console.WriteLine("[6] Zero-copy System.IO.Pipelines binary upload:");
var pipe = new Pipe();
var uploadBytes = Encoding.UTF8.GetBytes("Raw streamed payload directly through PipeReader with zero intermediate buffers.");
await pipe.Writer.WriteAsync(uploadBytes);
await pipe.Writer.CompleteAsync();

var uploadTransport = CreateAuthedTransport(sessionCookie, "en").WithInputPipe(pipe.Reader);
var uploaded = await dispatcher.SendAsync(new UploadPayloadCommand("manifest.bin"), uploadTransport);
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"    Streamed bytes read: {uploaded.Value} / {uploadBytes.Length}"));

Console.WriteLine();
Console.WriteLine("[7] Streaming query (IAsyncEnumerable):");
var streamTransport = CreateAuthedTransport(sessionCookie, "de");
var ticks = new List<string>();

await foreach (var tick in dispatcher.StreamAsync(new CountdownStreamQuery(3), streamTransport))
{
   ticks.Add(tick);
}

Console.WriteLine($"    Stream items: {string.Join(", ", ticks)}");

Console.WriteLine();
Console.WriteLine("[8] Logout -> instant token revocation:");
var logoutTransport = CreateAuthedTransport(sessionCookie, "en");
await dispatcher.SendAsync(new LogoutCommand(), logoutTransport);

var postLogout = await dispatcher.SendAsync(new GetProfileQuery(), CreateAuthedTransport(sessionCookie, "en"));
Console.WriteLine($"    Post-logout access -> {postLogout.Error.Kind}: {postLogout.Error.Message}");

static InMemoryTransportContext CreateAuthedTransport(string sessionCookie, string language)
   => new InMemoryTransportContext()
      .WithCookie("beskar_sid", sessionCookie)
      .WithMetadata("Accept-Language", language);
