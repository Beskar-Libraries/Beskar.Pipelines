using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Dispatch;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.Transports;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class AcceptLanguageAndCorrelationMatrixTests
{
   [Test]
   [Arguments("en", "en")]
   [Arguments("DE", "de")]
   [Arguments("es-MX", "es")]
   [Arguments("de-AT", "de")]
   [Arguments("en-GB", "en")]
   [Arguments("fr-FR, de-DE;q=0.9, en;q=0.8", "de")]
   [Arguments("fr;q=1.0, es;q=0.7, de;q=0.8", "de")]
   [Arguments("en;q=0.5, de;q=0.5", "en")]
   [Arguments("de;q=0, es;q=0.2", "es")]
   [Arguments("de;q=0.000, en;q=0.001", "en")]
   [Arguments("de;Q=0.9, en;Q=0.4", "de")]
   [Arguments("de;foo=bar;q=0.9, en;q=0.4", "de")]
   [Arguments("de;foo=bar, en;q=0.5", "de")]
   [Arguments("de;q=1.0, en;q=0.9", "de")]
   [Arguments("de;q=1.001, es;q=0.3", "es")]
   [Arguments("de;q=-0.5, es;q=0.3", "es")]
   [Arguments("de;q=nan, es;q=0.3", "es")]
   [Arguments("de;q=xyz, es;q=0.3", "es")]
   [Arguments("*, es;q=0.4", "es")]
   [Arguments("*", null)]
   [Arguments("fr-FR, ja-JP", null)]
   [Arguments("de;q=0, en;q=0", null)]
   [Arguments("", null)]
   [Arguments("   ", null)]
   [Arguments(",,, ;;; ,", null)]
   [Arguments("  de-CH ; q=0.85 , en-US ; q=0.84 ", "de")]
   public async Task AcceptLanguageParserNegotiatesRfc9110HeadersCorrectly(string header, string? expected)
   {
      string[] supported = ["en", "de", "es"];
      var actual = AcceptLanguageParser.Negotiate(header.AsSpan(), supported);

      await Assert.That(actual).IsEqualTo(expected);
   }

   [Test]
   public async Task AcceptLanguageParserHandlesEmptySupportedList()
   {
      string[] empty = [];

      await Assert.That(AcceptLanguageParser.Negotiate("en-US,de;q=0.8".AsSpan(), empty)).IsNull();
      await Assert.That(AcceptLanguageParser.MatchSupported("en".AsSpan(), empty)).IsNull();
   }

   [Test]
   [MatrixDataSource]
   public async Task DictionaryPipelineLocalizerResolvesAllBuiltInKeysAcrossLanguages(
      [Matrix("en", "de", "es")] string language,
      [Matrix(
         "auth.unauthorized",
         "auth.invalid_token",
         "auth.forbidden",
         "ratelimit.exceeded",
         "validation.failed",
         "not_found",
         "unexpected",
         "pipeline.timeout",
         "idempotency.key_required",
         "idempotency.in_progress",
         "pipeline.concurrency_exceeded",
         "feature.disabled")] string key)
   {
      var localizer = new DictionaryPipelineLocalizer();
      var localized = localizer.GetString(language, key);

      await Assert.That(string.IsNullOrWhiteSpace(localized)).IsFalse();
      await Assert.That(localized).IsNotEqualTo(key);
   }

   [Test]
   [Arguments("fr", "auth.unauthorized", "Authentication is required.")]
   [Arguments("en", "unknown.custom.key", "unknown.custom.key")]
   [Arguments("de", "custom.override", "Hallo Custom")]
   [Arguments("en", "custom.override", "Hello Custom")]
   [Arguments("ja", "custom.override", "Hello Custom")]
   public async Task DictionaryPipelineLocalizerHandlesFallbacksAndCustomTranslations(
      string language,
      string key,
      string expected)
   {
      var custom = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
      {
         ["en"] = new Dictionary<string, string>(StringComparer.Ordinal) { ["custom.override"] = "Hello Custom" },
         ["de"] = new Dictionary<string, string>(StringComparer.Ordinal) { ["custom.override"] = "Hallo Custom" }
      };

      var localizer = new DictionaryPipelineLocalizer("en", custom);
      await Assert.That(localizer.GetString(language, key)).IsEqualTo(expected);
   }

   [Test]
   [Arguments("a", true, "a")]
   [Arguments("req-123_ABC.9", true, "req-123_ABC.9")]
   [Arguments("  trimmed-id  ", true, "trimmed-id")]
   [Arguments("", false, null)]
   [Arguments("   ", false, null)]
   [Arguments("bad\rline", false, null)]
   [Arguments("bad\nline", false, null)]
   [Arguments("bad\0null", false, null)]
   [Arguments("bad\ttab", false, null)]
   [Arguments("bad\u0001ctrl", false, null)]
   [Arguments("bad\u001Fctrl", false, null)]
   [Arguments("bad\u007Fdel", false, null)]
   [Arguments("trailing\r\n", false, null)]
   [Arguments("\r\nleading", false, null)]
   [Arguments("\tleading", false, null)]
   [Arguments("bad\u0085nel", false, null)]
   [Arguments("bad\u00E9latin", false, null)]
   [Arguments("bad\u2028sep", false, null)]
   [Arguments("bad\u2029sep", false, null)]
   [Arguments("has space", false, null)]
   public async Task ApplyCorrelationValidatesControlCharsAndTrimsSafeIncomingHeaders(
      string incoming,
      bool shouldPreserve,
      string? expected)
   {
      var transport = new InMemoryTransportContext().WithMetadata("X-Correlation-Id", incoming);
      var ctx = new PipelineContext();
      ctx.Initialize(transport, 0);

      PipelineContextHelper.ApplyCorrelation(ctx);

      if (shouldPreserve)
      {
         await Assert.That(ctx.CorrelationId).IsEqualTo(expected);
         await Assert.That(transport.ResponseMetadata["X-Correlation-Id"]).IsEqualTo(expected);
      }
      else
      {
         await Assert.That(ctx.CorrelationId.Length).IsEqualTo(16);
         await Assert.That(ctx.CorrelationId).IsNotEqualTo(incoming);
         await Assert.That(transport.ResponseMetadata["X-Correlation-Id"]).IsEqualTo(ctx.CorrelationId);
      }
   }

   [Test]
   [Arguments(128, true)]
   [Arguments(129, false)]
   public async Task ApplyCorrelationEnforcesExact128CharLengthBoundary(int length, bool shouldPreserve)
   {
      var id = new string('x', length);
      var transport = new InMemoryTransportContext().WithMetadata("X-Correlation-Id", id);
      var ctx = new PipelineContext();
      ctx.Initialize(transport, 0);

      PipelineContextHelper.ApplyCorrelation(ctx);

      if (shouldPreserve)
      {
         await Assert.That(ctx.CorrelationId).IsEqualTo(id);
      }
      else
      {
         await Assert.That(ctx.CorrelationId.Length).IsEqualTo(16);
      }
   }

   [Test]
   public async Task ApplyCorrelationNormalizesAndSanitizesPrePopulatedContextCorrelationId()
   {
      var trailingCrlfTransport = new InMemoryTransportContext(correlationId: "abc\r\n");
      var crlfCtx = new PipelineContext();
      crlfCtx.Initialize(trailingCrlfTransport, 0);

      PipelineContextHelper.ApplyCorrelation(crlfCtx);

      await Assert.That(crlfCtx.CorrelationId.Contains('\r')).IsFalse();
      await Assert.That(crlfCtx.CorrelationId.Contains('\n')).IsFalse();
      await Assert.That(crlfCtx.CorrelationId.Length).IsEqualTo(16);
      await Assert.That(trailingCrlfTransport.ResponseMetadata["X-Correlation-Id"]).IsEqualTo(crlfCtx.CorrelationId);

      var paddedTransport = new InMemoryTransportContext(correlationId: "  req-42  ");
      var paddedCtx = new PipelineContext();
      paddedCtx.Initialize(paddedTransport, 0);

      PipelineContextHelper.ApplyCorrelation(paddedCtx);

      await Assert.That(paddedCtx.CorrelationId).IsEqualTo("req-42");
      await Assert.That(paddedTransport.ResponseMetadata["X-Correlation-Id"]).IsEqualTo("req-42");
   }

   [Test]
   [Arguments("X-Lang", "de", null, "es", "de")]
   [Arguments("X-Lang", "invalid", "es", "en", "es")]
   [Arguments("X-Lang", null, "invalid", "de-DE,en;q=0.5", "de")]
   [Arguments("X-Lang", null, null, "fr-FR", "en")]
   [Arguments("X-Lang", null, null, null, "en")]
   public async Task ApplyLanguageFollowsOverrideCookieAcceptLanguageDefaultPrecedence(
      string overrideKey,
      string? headerOverride,
      string? cookieLang,
      string? acceptLang,
      string expected)
   {
      var transport = new InMemoryTransportContext();

      if (headerOverride is not null)
      {
         transport.WithMetadata(overrideKey, headerOverride);
      }

      if (cookieLang is not null)
      {
         transport.WithCookie("beskar_lang", cookieLang);
      }

      if (acceptLang is not null)
      {
         transport.WithMetadata("Accept-Language", acceptLang);
      }

      var ctx = new PipelineContext();
      ctx.Initialize(transport, 0);

      var options = new LanguageOptions
      {
         DefaultLanguage = "en",
         SupportedLanguages = ["en", "de", "es"],
         OverrideMetadataKey = overrideKey
      };

      PipelineContextHelper.ApplyLanguage(ctx, options);

      await Assert.That(ctx.Language).IsEqualTo(expected);
      await Assert.That(transport.ResponseMetadata["Content-Language"]).IsEqualTo(expected);
   }
}
