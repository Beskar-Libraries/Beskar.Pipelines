using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Observability;
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class PipelineMetricsAndObservabilityTests
{
   [Test]
   public async Task PipelineMetricsEmitsOpenTelemetryInstrumentsAcrossStages()
   {
      var clock = new ManualTimeProvider();
      var recorded = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
      var durationCount = 0;

      using var listener = new MeterListener();
      listener.InstrumentPublished = (instrument, l) =>
      {
         if (instrument.Meter.Name == PipelineMetrics.MeterName)
         {
            l.EnableMeasurementEvents(instrument);
         }
      };

      listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
      {
         recorded.AddOrUpdate(instrument.Name, value, (_, existing) => existing + value);
      });

      listener.SetMeasurementEventCallback<double>((instrument, _, _, _) =>
      {
         if (instrument.Name == "beskar.pipelines.duration")
         {
            Interlocked.Increment(ref durationCount);
         }
      });

      listener.Start();

      var services = new ServiceCollection();
      services
         .AddBeskarPipelines(o => o.EnableMetrics = true)
         .UseTimeProvider(clock)
         .UseHmacAuthentication(o => o.SecretKey = "metrics-test-signing-key-32bytes!")
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var metrics = provider.GetRequiredService<PipelineMetrics>();
      var token = auth.IssueToken(new PipelinePrincipal("u-m", "M", "t1", ["admin"], ["orders:write"], clock.GetUtcNow().AddHours(1)));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      await dispatcher.SendAsync(new TestProtectedCommand(1), new InMemoryTransportContext());
      await dispatcher.SendAsync(new TestProtectedCommand(0), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));
      await dispatcher.SendAsync(new TestProtectedCommand(1), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));
      await dispatcher.SendAsync(new TestProtectedCommand(2), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));
      await dispatcher.SendAsync(new TestProtectedCommand(3), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));

      var idem1 = new InMemoryTransportContext().WithMetadata("Idempotency-Key", "m-key-1");
      var idem2 = new InMemoryTransportContext().WithMetadata("Idempotency-Key", "m-key-1");
      await dispatcher.SendAsync(new TestIdempotentCommand(false), idem1);
      await dispatcher.SendAsync(new TestIdempotentCommand(false), idem2);

      var cache1 = new InMemoryTransportContext().WithCookie("beskar_sid", token);
      var cache2 = new InMemoryTransportContext().WithCookie("beskar_sid", token);
      await dispatcher.SendAsync(new TestCachedQuery(55), cache1);
      await dispatcher.SendAsync(new TestCachedQuery(55), cache2);

      var snapshot = metrics.CaptureSnapshot();

      await Assert.That(durationCount).IsGreaterThanOrEqualTo(9);
      await Assert.That(recorded.GetValueOrDefault("beskar.pipelines.requests")).IsGreaterThanOrEqualTo(9);
      await Assert.That(recorded.GetValueOrDefault("beskar.pipelines.validation_failures")).IsGreaterThanOrEqualTo(1);
      await Assert.That(recorded.GetValueOrDefault("beskar.pipelines.auth_failures")).IsGreaterThanOrEqualTo(1);
      await Assert.That(recorded.GetValueOrDefault("beskar.pipelines.rate_limit_hits")).IsGreaterThanOrEqualTo(1);
      await Assert.That(recorded.GetValueOrDefault("beskar.pipelines.idempotent_replays")).IsGreaterThanOrEqualTo(1);
      await Assert.That(recorded.GetValueOrDefault("beskar.pipelines.cache_hits")).IsGreaterThanOrEqualTo(1);
      await Assert.That(snapshot.TotalRequests).IsEqualTo(9);
      await Assert.That(snapshot.ValidationFailures).IsEqualTo(1);
      await Assert.That(snapshot.AuthFailures).IsEqualTo(1);
      await Assert.That(snapshot.RateLimitHits).IsEqualTo(1);
      await Assert.That(snapshot.IdempotentReplays).IsEqualTo(1);
      await Assert.That(snapshot.CacheHits).IsEqualTo(1);
   }
}
