using System.Globalization;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Interfaces;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.DependencyInjection;
using Beskar.FeatureFlags.Evaluation;
using Beskar.FeatureFlags.Stores;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Dispatch;
using Beskar.Pipelines.FeatureFlags.DependencyInjection;
using Beskar.Pipelines.FeatureFlags.Extensions;
using Beskar.Pipelines.FeatureFlags.Options;
using Beskar.Pipelines.FeatureFlags.Stages;
using Beskar.Pipelines.FeatureFlags.Tests.Fixtures;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beskar.Pipelines.FeatureFlags.Tests.Suites;

public sealed class FeatureFlagsEdgeCasesAndPrecedenceTests
{
   [Test]
   public async Task FailOpenDefaultAllowsUndefinedFlagAndGlobalKillSwitchOverridesEnabledFlags()
   {
      var services = new ServiceCollection();
      services.AddBeskarFeatureFlags();
      services
         .AddBeskarPipelines()
         .UseFeatureFlags(o => o.WriteBlockedReasonHeader = true)
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var store = provider.GetRequiredService<IMutableFlagStore>();

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var allowedUndefined = await dispatcher.SendAsync(new FailOpenDefaultQuery(), new InMemoryTransportContext());
      await Assert.That(allowedUndefined.IsSuccess).IsTrue();
      await Assert.That(allowedUndefined.Value).IsEqualTo("fail-open-ok");

      await store.SetAsync(FlagDefinition.CreateBoolean("dark.feature", enabled: true));
      await store.SetGlobalKillSwitchAsync(active: true);

      var transport = new InMemoryTransportContext();
      var killed = await dispatcher.SendAsync(new DarkLaunchQuery(), transport);

      await Assert.That(killed.IsFailure).IsTrue();
      await Assert.That(killed.Error.Kind).IsEqualTo(PipelineErrorKind.NotFound);
      await Assert.That(transport.ResponseMetadata["X-Feature-Gate-Reason"]).IsEqualTo("GlobalKillSwitch");
   }

   [Test]
   public async Task BlockedReasonHeaderRespectsDisabledFlagAndCustomHeaderName()
   {
      var noHeaderServices = new ServiceCollection();
      noHeaderServices.AddBeskarFeatureFlags();
      noHeaderServices
         .AddBeskarPipelines()
         .UseFeatureFlags(o => o.WriteBlockedReasonHeader = false)
         .AddGeneratedPipelineHandlers();

      await using (var provider = noHeaderServices.BuildServiceProvider())
      await using (var scope = provider.CreateAsyncScope())
      {
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
         var t = new InMemoryTransportContext();
         var res = await dispatcher.SendAsync(new DarkLaunchQuery(), t);

         await Assert.That(res.IsFailure).IsTrue();
         await Assert.That(t.ResponseMetadata.ContainsKey("X-Feature-Gate-Reason")).IsFalse();
      }

      var customHeaderServices = new ServiceCollection();
      customHeaderServices.AddBeskarFeatureFlags();
      customHeaderServices
         .AddBeskarPipelines()
         .UseFeatureFlags(o =>
         {
            o.WriteBlockedReasonHeader = true;
            o.BlockedReasonHeaderName = "X-Custom-Gate";
         })
         .AddGeneratedPipelineHandlers();

      await using (var provider = customHeaderServices.BuildServiceProvider())
      await using (var scope = provider.CreateAsyncScope())
      {
         var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
         var t = new InMemoryTransportContext();
         var res = await dispatcher.SendAsync(new DarkLaunchQuery(), t);

         await Assert.That(res.IsFailure).IsTrue();
         await Assert.That(t.ResponseMetadata.ContainsKey("X-Custom-Gate")).IsTrue();
      }
   }

   [Test]
   public async Task DeterministicPercentageRolloutIsStablePerUserAndDistributesAcrossUsers()
   {
      var services = new ServiceCollection();
      services.AddBeskarFeatureFlags();
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "ff-rollout-signing-key-32-bytes!")
         .UseFeatureFlags()
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();

      await store.SetAsync(FlagDefinition.CreateBoolean("rollout.half", enabled: true).WithRolloutPercentage(50d));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var enabledCount = 0;

      for (var i = 0; i < 100; i++)
      {
         var uid = string.Create(CultureInfo.InvariantCulture, $"cohort-user-{i}");
         var token = auth.IssueToken(new PipelinePrincipal(uid, uid, "t1", [], [], DateTimeOffset.UtcNow.AddHours(1)));

         var r1 = await dispatcher.SendAsync(
            new CustomCodeRolloutQuery(),
            new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));

         var r2 = await dispatcher.SendAsync(
            new CustomCodeRolloutQuery(),
            new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));

         await Assert.That(r1.IsSuccess).IsEqualTo(r2.IsSuccess);

         if (r1.IsSuccess)
         {
            enabledCount++;
         }
      }

      await Assert.That(enabledCount).IsGreaterThan(20);
      await Assert.That(enabledCount).IsLessThan(80);
   }

   [Test]
   public async Task StagePrecedenceSkipsRateLimitWhenGatedOffAndLocalizesCustomErrorCode()
   {
      var localizer = new DictionaryPipelineLocalizer(
         defaultLanguage: "en",
         customTranslations: new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
         {
            ["en"] = new Dictionary<string, string>(StringComparer.Ordinal) { ["custom.beta_closed"] = "Beta wave closed." },
            ["de"] = new Dictionary<string, string>(StringComparer.Ordinal) { ["custom.beta_closed"] = "Beta-Welle geschlossen." }
         });

      var services = new ServiceCollection();
      services.AddBeskarFeatureFlags();
      services
         .AddBeskarPipelines()
         .UseLocalization(o => o.SupportedLanguages = ["en", "de"])
         .UseHmacAuthentication(o => o.SecretKey = "ff-precedence-signing-key-32byte")
         .UseFeatureFlags()
         .AddGeneratedPipelineHandlers();

      services.Replace(ServiceDescriptor.Singleton<IPipelineLocalizer>(localizer));

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var token = auth.IssueToken(new PipelinePrincipal("u-prec", "Prec", "t1", [], [], DateTimeOffset.UtcNow.AddHours(1)));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      for (var i = 0; i < 5; i++)
      {
         var blocked = await dispatcher.SendAsync(
            new CustomCodeRolloutQuery(),
            new InMemoryTransportContext()
               .WithMetadata("Authorization", $"Bearer {token}")
               .WithMetadata("Accept-Language", "de"));

         await Assert.That(blocked.Error.Code).IsEqualTo("custom.beta_closed");
         await Assert.That(blocked.Error.Message).IsEqualTo("Beta-Welle geschlossen.");
      }

      await store.SetAsync(FlagDefinition.CreateBoolean("rollout.half", enabled: true));

      var ok1 = await dispatcher.SendAsync(new CustomCodeRolloutQuery(), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));
      var ok2 = await dispatcher.SendAsync(new CustomCodeRolloutQuery(), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));
      var limited = await dispatcher.SendAsync(new CustomCodeRolloutQuery(), new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}"));

      await Assert.That(ok1.IsSuccess).IsTrue();
      await Assert.That(ok2.IsSuccess).IsTrue();
      await Assert.That(limited.Error.Kind).IsEqualTo(PipelineErrorKind.RateLimited);
   }

   [Test]
   public async Task NullEnricherNullContributorDisabledAppVersionAndUndecoratedStageWorkSafely()
   {
      var store = new InMemoryFlagStore();
      await store.SetAsync(new FlagDefinition
      {
         Key = "contrib.flag",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         KillSwitchValue = FlagValue.False,
         FallthroughValue = FlagValue.False,
         Rules =
         [
            new FlagRule
            {
               Id = "env-check",
               Conditions = [FlagCondition.Equal("environment", "qa")],
               ServeValue = FlagValue.True
            }
         ]
      });

      var evaluator = new FlagEvaluator(store);
      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseFeatureFlags(evaluator, o =>
         {
            o.Environment = "qa";
            o.AppVersionHeaderName = null;
            o.ContextEnricher = static (_, _) => null!;
         })
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var res = await dispatcher.SendAsync(
         new NullContributorCommand(),
         new InMemoryTransportContext().WithMetadata("X-App-Version", "9.9.9"));

      await Assert.That(res.IsSuccess).IsTrue();
      await Assert.That(res.Value).IsEqualTo(42);

      var anonCtx = new PipelineContext();
      anonCtx.Initialize(new InMemoryTransportContext(correlationId: "corr-session-fallback").WithMetadata("X-App-Version", "3.0.0"), 0);
      var anonDefaultFlagCtx = anonCtx.ToFlagContext(new PipelineFeatureFlagOptions());

      await Assert.That(anonDefaultFlagCtx.SessionId).IsNull();
      await Assert.That(anonDefaultFlagCtx.AppVersion).IsNull();

      var anonOptInFlagCtx = anonCtx.ToFlagContext(new PipelineFeatureFlagOptions
      {
         AppVersionHeaderName = null,
         UseCorrelationIdAsAnonymousSessionId = true
      });

      await Assert.That(anonOptInFlagCtx.SessionId).IsEqualTo("corr-session-fallback");
      await Assert.That(anonOptInFlagCtx.AppVersion).IsNull();

      var authCtx = new PipelineContext();
      authCtx.Initialize(new InMemoryTransportContext(correlationId: "corr-ignored"), 0);
      authCtx.Principal = new PipelinePrincipal("u-9", "Nine", "t9", [], [], DateTimeOffset.UtcNow.AddHours(1), "tok-session-win");
      var authFlagCtx = authCtx.ToFlagContext();

      await Assert.That(authFlagCtx.SessionId).IsEqualTo("tok-session-win");

      var directStage = new FeatureGateStage<UngatedQuery, PipelineResult<int>>(evaluator, new DictionaryPipelineLocalizer());
      var next = new QueryHandlerInvoker<UngatedQuery, PipelineResult<int>>(new UngatedHandler());
      var passRes = await directStage.ExecuteAsync(new UngatedQuery(), authCtx, next, CancellationToken.None);

      await Assert.That(passRes.IsSuccess).IsTrue();
      await Assert.That(passRes.Value).IsEqualTo(9);
   }

   [Test]
   public async Task FeatureGateKillSwitchUnavailableIsNeverAmplifiedByRetryStage()
   {
      var blockedEvaluations = 0;
      var store = new InMemoryFlagStore();
      await store.SetAsync(FlagDefinition.CreateBoolean("kill.retry", enabled: false));

      var evaluator = new FlagEvaluator(store);
      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseFeatureFlags(evaluator, o => o.OnGateBlocked = (_, _, _) => Interlocked.Increment(ref blockedEvaluations))
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var result = await dispatcher.SendAsync(new KillSwitchRetryCommand(), new InMemoryTransportContext());

      await Assert.That(result.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(result.Error.Code).IsEqualTo("custom.maint");
      await Assert.That(blockedEvaluations).IsEqualTo(1);
   }
}
