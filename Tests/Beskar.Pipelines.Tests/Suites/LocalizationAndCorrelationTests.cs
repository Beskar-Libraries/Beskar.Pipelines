using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class LocalizationAndCorrelationTests
{
   [Test]
   public async Task AcceptLanguageParserRanksByQualityAndFallsBackToPrimarySubtag()
   {
      string[] supported = ["en", "de", "es"];

      await Assert.That(AcceptLanguageParser.Negotiate("fr-CH;q=0.4, de-DE;q=0.9, en;q=0.8", supported)).IsEqualTo("de");
      await Assert.That(AcceptLanguageParser.Negotiate("es-MX;q=0.7, en-US;q=0.5", supported)).IsEqualTo("es");
      await Assert.That(AcceptLanguageParser.Negotiate("ja-JP, ko-KR;q=0.8", supported)).IsNull();
      await Assert.That(AcceptLanguageParser.Negotiate("de;q=0, en;q=0.5", supported)).IsEqualTo("en");
      await Assert.That(AcceptLanguageParser.Negotiate("", supported)).IsNull();
   }

   [Test]
   public async Task DictionaryLocalizerResolvesBuiltInAndCustomTranslationsWithFallback()
   {
      var custom = new Dictionary<string, IReadOnlyDictionary<string, string>>
      {
         ["de"] = new Dictionary<string, string> { ["orders.closed"] = "Bestellung geschlossen." },
         ["en"] = new Dictionary<string, string> { ["orders.closed"] = "Order closed." }
      };

      var localizer = new DictionaryPipelineLocalizer("en", custom);

      await Assert.That(localizer.GetString("de", "feature.disabled")).IsEqualTo("Diese Funktion ist derzeit nicht verfügbar.");
      await Assert.That(localizer.GetString("es", "auth.forbidden")).IsEqualTo("No tienes permiso para realizar esta acción.");
      await Assert.That(localizer.GetString("de", "orders.closed")).IsEqualTo("Bestellung geschlossen.");
      await Assert.That(localizer.GetString("fr", "orders.closed")).IsEqualTo("Order closed.");
      await Assert.That(localizer.GetString("en", "unknown.key")).IsEqualTo("unknown.key");
   }

   [Test]
   public async Task LanguageCookieOverridesAcceptLanguageHeader()
   {
      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseLocalization(o =>
         {
            o.DefaultLanguage = "en";
            o.SupportedLanguages = ["en", "de", "es"];
            o.CookieName = "lang_pref";
         })
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var transport = new InMemoryTransportContext()
         .WithMetadata("Accept-Language", "es-ES")
         .WithCookie("lang_pref", "de");

      var result = await dispatcher.SendAsync(new TestAnonymousCommand("hi"), transport);

      await Assert.That(result.IsSuccess).IsTrue();
      await Assert.That(result.Value).IsEqualTo("anon:hi:de");
   }

   [Test]
   public async Task CorrelationStageSanitizesHeaderInjectionAndGeneratesFallbackId()
   {
      var services = new ServiceCollection();
      services.AddBeskarPipelines().AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var valid = new InMemoryTransportContext().WithMetadata("X-Correlation-Id", "req-abc-123");
      await dispatcher.SendAsync(new TestAnonymousCommand("v"), valid);
      await Assert.That(valid.ResponseMetadata["X-Correlation-Id"]).IsEqualTo("req-abc-123");

      var injected = new InMemoryTransportContext()
         .WithMetadata("X-Correlation-Id", "abc123\r\nX-Evil: injected");

      await dispatcher.SendAsync(new TestAnonymousCommand("x"), injected);

      var sanitized = injected.ResponseMetadata["X-Correlation-Id"];

      await Assert.That(sanitized.Contains("X-Evil", StringComparison.Ordinal)).IsFalse();
      await Assert.That(sanitized.Contains('\r')).IsFalse();
      await Assert.That(sanitized.Contains('\n')).IsFalse();
      await Assert.That(sanitized.Length).IsEqualTo(16);

      var oversized = new InMemoryTransportContext().WithMetadata("X-Correlation-Id", new string('a', 200));
      await dispatcher.SendAsync(new TestAnonymousCommand("o"), oversized);
      await Assert.That(oversized.ResponseMetadata["X-Correlation-Id"].Length).IsEqualTo(16);

      var empty = new InMemoryTransportContext();
      await dispatcher.SendAsync(new TestAnonymousCommand("y"), empty);

      await Assert.That(empty.ResponseMetadata.TryGetValue("X-Correlation-Id", out var generated)).IsTrue();
      await Assert.That(string.IsNullOrWhiteSpace(generated)).IsFalse();
   }
}
