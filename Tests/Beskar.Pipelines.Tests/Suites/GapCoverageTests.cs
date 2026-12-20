using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Observability;
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class GapCoverageTests
{
   [Test]
   public async Task CacheKeyableQueryUsesCustomCacheKeyAcrossDistinctReferenceInstances()
   {
      var clock = new ManualTimeProvider();
      var services = new ServiceCollection();

      services
         .AddBeskarPipelines()
         .UseTimeProvider(clock)
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      await using var scope = provider.CreateAsyncScope();

      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var handler = scope.ServiceProvider.GetRequiredService<TestCacheKeyableHandler>();

      var t1 = new InMemoryTransportContext();
      var r1 = await dispatcher.SendAsync(new TestCacheKeyableQuery(7, "noise-a"), t1);

      var t2 = new InMemoryTransportContext();
      var r2 = await dispatcher.SendAsync(new TestCacheKeyableQuery(7, "noise-b"), t2);

      var t3 = new InMemoryTransportContext();
      var r3 = await dispatcher.SendAsync(new TestCacheKeyableQuery(8, "noise-a"), t3);

      await Assert.That(r1.IsSuccess).IsTrue();
      await Assert.That(r1.Value).IsEqualTo(701);
      await Assert.That(t1.ResponseMetadata["X-Cache"]).IsEqualTo("MISS");

      await Assert.That(r2.IsSuccess).IsTrue();
      await Assert.That(r2.Value).IsEqualTo(701);
      await Assert.That(t2.ResponseMetadata["X-Cache"]).IsEqualTo("HIT");

      await Assert.That(r3.IsSuccess).IsTrue();
      await Assert.That(r3.Value).IsEqualTo(802);
      await Assert.That(t3.ResponseMetadata["X-Cache"]).IsEqualTo("MISS");
      await Assert.That(handler.Calls).IsEqualTo(2);
   }

   [Test]
   public async Task MetricsCountersRecordTimeoutsUnhandledExceptionsRetriesAndConcurrencyRejections()
   {
      var clock = new ManualTimeProvider();
      var services = new ServiceCollection();

      services
         .AddBeskarPipelines()
         .UseTimeProvider(clock)
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      var metrics = provider.GetRequiredService<PipelineMetrics>();

      await using var scope1 = provider.CreateAsyncScope();
      await using var scope2 = provider.CreateAsyncScope();
      var dispatcher1 = scope1.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var dispatcher2 = scope2.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var slowGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var slowTask = dispatcher1.SendAsync(new TestSlowCommand(slowGate), new InMemoryTransportContext()).AsTask();
      clock.Advance(TimeSpan.FromMilliseconds(60));
      var timeoutResult = await slowTask;

      await Assert.That(timeoutResult.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      slowGate.TrySetResult();

      var throwResult = await dispatcher1.SendAsync(new TestThrowingCommand("boom"), new InMemoryTransportContext());
      await Assert.That(throwResult.Error.Kind).IsEqualTo(PipelineErrorKind.Unexpected);

      var retryResult = await dispatcher1.SendAsync(new TestFlakyCommand(2), new InMemoryTransportContext());
      await Assert.That(retryResult.IsSuccess).IsTrue();

      var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var inFlight = dispatcher1.SendAsync(new TestBlockingCommand(started, release), new InMemoryTransportContext()).AsTask();

      await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

      var rejected = await dispatcher2.SendAsync(new TestBlockingCommand(new TaskCompletionSource(), new TaskCompletionSource()), new InMemoryTransportContext());
      await Assert.That(rejected.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);

      release.TrySetResult();
      var completed = await inFlight;
      await Assert.That(completed.IsSuccess).IsTrue();

      var snap = metrics.CaptureSnapshot();

      await Assert.That(snap.Timeouts).IsEqualTo(1);
      await Assert.That(snap.UnhandledExceptions).IsEqualTo(1);
      await Assert.That(snap.Retries).IsEqualTo(2);
      await Assert.That(snap.ConcurrencyRejections).IsEqualTo(1);
      await Assert.That(snap.TotalRequests).IsGreaterThanOrEqualTo(5);
   }

   [Test]
   public async Task EnableMetricsFalseOmitsMetricsRegistrationAndDispatchesCleanly()
   {
      var services = new ServiceCollection();

      services
         .AddBeskarPipelines(o => o.EnableMetrics = false)
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await Assert.That(provider.GetService<PipelineMetrics>()).IsNull();

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var ok = await dispatcher.SendAsync(new TestPingQuery(5), new InMemoryTransportContext());
      var thrown = await dispatcher.SendAsync(new TestThrowingCommand("ignored"), new InMemoryTransportContext());
      var retried = await dispatcher.SendAsync(new TestFlakyCommand(1), new InMemoryTransportContext());

      await Assert.That(ok).IsEqualTo(6);
      await Assert.That(thrown.Error.Kind).IsEqualTo(PipelineErrorKind.Unexpected);
      await Assert.That(retried.IsSuccess).IsTrue();
   }

   [Test]
   public async Task UseLocalizationWithCustomTranslationsOverridesBuiltInAndAddsCustomKeys()
   {
      var custom = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
      {
         ["en"] = new Dictionary<string, string>(StringComparer.Ordinal)
         {
            ["auth.unauthorized"] = "Custom English Unauthorized",
            ["app.welcome"] = "Welcome!"
         },
         ["de"] = new Dictionary<string, string>(StringComparer.Ordinal)
         {
            ["auth.unauthorized"] = "Eigene deutsche Sperre",
            ["app.welcome"] = "Willkommen!"
         }
      };

      var services = new ServiceCollection();

      services
         .AddBeskarPipelines()
         .UseLocalization(
            o =>
            {
               o.DefaultLanguage = "en";
               o.SupportedLanguages = ["en", "de"];
            },
            custom)
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      var localizer = provider.GetRequiredService<IPipelineLocalizer>();

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var enResult = await dispatcher.SendAsync(
         new TestProtectedCommand(1),
         new InMemoryTransportContext().WithMetadata("Accept-Language", "en"));

      var deResult = await dispatcher.SendAsync(
         new TestProtectedCommand(1),
         new InMemoryTransportContext().WithMetadata("Accept-Language", "de-AT"));

      await Assert.That(enResult.Error.Kind).IsEqualTo(PipelineErrorKind.Unauthorized);
      await Assert.That(enResult.Error.Message).IsEqualTo("Custom English Unauthorized");
      await Assert.That(deResult.Error.Message).IsEqualTo("Eigene deutsche Sperre");
      await Assert.That(localizer.GetString("de-DE", "app.welcome")).IsEqualTo("Willkommen!");
      await Assert.That(localizer.GetString("fr", "app.welcome")).IsEqualTo("Welcome!");
   }
}
