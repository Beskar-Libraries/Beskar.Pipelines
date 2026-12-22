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
using Beskar.Pipelines.FeatureFlags.DependencyInjection;
using Beskar.Pipelines.FeatureFlags.Extensions;
using Beskar.Pipelines.FeatureFlags.Options;
using Beskar.Pipelines.FeatureFlags.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.FeatureFlags.Tests.Suites;

public sealed class FeatureGateStageTests
{
   [Test]
   public async Task DisabledAndKillSwitchedFlagsBlockWithLocalizedErrorsAndOptionalHeader()
   {
      var blockedKeys = new List<string>();
      var services = new ServiceCollection();
      services.AddBeskarFeatureFlags();

      services
         .AddBeskarPipelines()
         .UseLocalization(o => o.SupportedLanguages = ["en", "de", "es"])
         .UseFeatureFlags(o =>
         {
            o.WriteBlockedReasonHeader = true;
            o.OnGateBlocked = (key, _, _) => blockedKeys.Add(key);
         })
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var store = provider.GetRequiredService<IMutableFlagStore>();

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var tMissing = new InMemoryTransportContext().WithMetadata("Accept-Language", "de");
      var missingRes = await dispatcher.SendAsync(new DarkLaunchQuery(), tMissing);

      await Assert.That(missingRes.IsFailure).IsTrue();
      await Assert.That(missingRes.Error.Kind).IsEqualTo(PipelineErrorKind.NotFound);
      await Assert.That(missingRes.Error.Message).IsEqualTo("Diese Funktion ist derzeit nicht verfügbar.");

      await store.SetAsync(FlagDefinition.CreateBoolean("dark.feature", enabled: true));

      var allowedRes = await dispatcher.SendAsync(new DarkLaunchQuery(), new InMemoryTransportContext());
      await Assert.That(allowedRes.Value).IsEqualTo("visible");

      await store.SetKillSwitchAsync("dark.feature", active: true);

      var tKilled = new InMemoryTransportContext().WithMetadata("Accept-Language", "es");
      var killedRes = await dispatcher.SendAsync(new DarkLaunchQuery(), tKilled);

      await Assert.That(killedRes.IsFailure).IsTrue();
      await Assert.That(killedRes.Error.Kind).IsEqualTo(PipelineErrorKind.NotFound);
      await Assert.That(killedRes.Error.Message).IsEqualTo("Esta función no está disponible actualmente.");
      await Assert.That(tKilled.ResponseMetadata["X-Feature-Gate-Reason"]).IsEqualTo("KillSwitch");
      await Assert.That(blockedKeys.Count).IsEqualTo(2);
   }

   [Test]
   public async Task AuthorizedTenantTargetingContributorAndSemVerWorkAfterAuthStage()
   {
      var services = new ServiceCollection();
      services.AddBeskarFeatureFlags();

      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "ff-test-signing-key-32-bytes!!!!")
         .UseFeatureFlags(o =>
         {
            o.Environment = "prod";
            o.Region = "eu-central-1";
            o.AppVersionHeaderName = "X-App-Version";
         })
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var store = provider.GetRequiredService<IMutableFlagStore>();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();

      await store.SetAsync(new FlagDefinition
      {
         Key = "checkout.v2",
         ValueKind = FlagValueKind.Boolean,
         Enabled = true,
         OffValue = FlagValue.False,
         KillSwitchValue = FlagValue.False,
         FallthroughValue = FlagValue.False,
         Rules =
         [
            new FlagRule
            {
               Id = "enterprise-semver",
               Conditions =
               [
                  FlagCondition.Equal("tenantId", "acme"),
                  FlagCondition.Equal("plan", "enterprise"),
                  FlagCondition.SemVerAtLeast("version", "2.0.0")
               ],
               ServeValue = FlagValue.True
            }
         ]
      });

      var acmeToken = auth.IssueToken(new PipelinePrincipal("u-1", "Din", "acme", [], [], DateTimeOffset.UtcNow.AddHours(1)));
      var otherToken = auth.IssueToken(new PipelinePrincipal("u-2", "Bo", "other", [], [], DateTimeOffset.UtcNow.AddHours(1)));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var ok = await dispatcher.SendAsync(
         new GatedCheckoutCommand("enterprise"),
         new InMemoryTransportContext()
            .WithMetadata("Authorization", $"Bearer {acmeToken}")
            .WithMetadata("X-App-Version", "2.4.1"));

      var oldVersion = await dispatcher.SendAsync(
         new GatedCheckoutCommand("enterprise"),
         new InMemoryTransportContext()
            .WithMetadata("Authorization", $"Bearer {acmeToken}")
            .WithMetadata("X-App-Version", "1.9.0"));

      var wrongPlan = await dispatcher.SendAsync(
         new GatedCheckoutCommand("starter"),
         new InMemoryTransportContext()
            .WithMetadata("Authorization", $"Bearer {acmeToken}")
            .WithMetadata("X-App-Version", "2.4.1"));

      var wrongTenant = await dispatcher.SendAsync(
         new GatedCheckoutCommand("enterprise"),
         new InMemoryTransportContext()
            .WithMetadata("Authorization", $"Bearer {otherToken}")
            .WithMetadata("X-App-Version", "2.4.1"));

      await Assert.That(ok.Value).IsEqualTo("ok:u-1:enterprise");
      await Assert.That(oldVersion.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(wrongPlan.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(wrongTenant.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
   }

   [Test]
   public async Task MultipleFeatureGatesRequireAllFlagsAndPreserveRetryAfter()
   {
      var services = new ServiceCollection();
      services.AddBeskarFeatureFlags();
      services.AddBeskarPipelines().UseFeatureFlags().AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      var store = provider.GetRequiredService<IMutableFlagStore>();

      await store.SetAsync(FlagDefinition.CreateBoolean("gate.a", enabled: true));
      await store.SetAsync(FlagDefinition.CreateBoolean("gate.b", enabled: false));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var partial = await dispatcher.SendAsync(new MultiGateCommand(), new InMemoryTransportContext());

      await Assert.That(partial.IsFailure).IsTrue();
      await Assert.That(partial.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
      await Assert.That(partial.Error.RetryAfterSeconds).IsEqualTo(45);

      await store.SetAsync(FlagDefinition.CreateBoolean("gate.b", enabled: true));

      var open = await dispatcher.SendAsync(new MultiGateCommand(), new InMemoryTransportContext());

      await Assert.That(open.IsSuccess).IsTrue();
      await Assert.That(open.Value).IsEqualTo(100);
   }

   [Test]
   public async Task ContextProjectionAndDirectEvaluatorOverloadWorkCleanly()
   {
      var store = new InMemoryFlagStore();
      await store.SetAsync(FlagDefinition.CreateBoolean("dark.feature", enabled: true));
      var evaluator = new FlagEvaluator(store);

      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseFeatureFlags(evaluator, o =>
         {
            o.IncludeLanguageAttribute = true;
            o.ContextEnricher = (_, ctx) => ctx.WithAttribute("enriched", "yes");
         })
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var result = await dispatcher.SendAsync(new DarkLaunchQuery(), new InMemoryTransportContext());

      var emptyCtx = new PipelineContext();
      emptyCtx.Initialize(new InMemoryTransportContext(correlationId: ""), 0);

      var emptyFlagCtx = emptyCtx.ToFlagContext();
      var enrichedFlagCtx = emptyCtx.ToFlagContext(new PipelineFeatureFlagOptions
      {
         IncludeLanguageAttribute = true,
         Environment = "staging",
         ContextEnricher = (_, c) => c.WithAttribute("custom", "v")
      });

      await Assert.That(result.Value).IsEqualTo("visible");
      await Assert.That(ReferenceEquals(emptyFlagCtx, FlagContext.Empty)).IsTrue();
      await Assert.That(enrichedFlagCtx.Environment).IsEqualTo("staging");
      await Assert.That(enrichedFlagCtx.TryGetAttribute("language", out var lang) && lang.SequenceEqual("en")).IsTrue();
      await Assert.That(enrichedFlagCtx.TryGetAttribute("custom", out var custom) && custom.SequenceEqual("v")).IsTrue();
   }

   [Test]
   public async Task DefaultRetryAfterSecondsAppliesWhenGateOmitsExplicitRetryAfter()
   {
      var services = new ServiceCollection();
      services.AddBeskarFeatureFlags();
      services
         .AddBeskarPipelines()
         .UseFeatureFlags(o => o.DefaultRetryAfterSeconds = 75)
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      var store = provider.GetRequiredService<IMutableFlagStore>();
      await store.SetAsync(FlagDefinition.CreateBoolean("kill.retry", enabled: false));
      await store.SetAsync(FlagDefinition.CreateBoolean("dark.feature", enabled: false));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var unavailable = await dispatcher.SendAsync(new KillSwitchRetryCommand(), new InMemoryTransportContext());
      var darkLaunch = await dispatcher.SendAsync(new DarkLaunchQuery(), new InMemoryTransportContext());

      await Assert.That(unavailable.IsFailure).IsTrue();
      await Assert.That(unavailable.Error.RetryAfterSeconds).IsEqualTo(75);
      await Assert.That(darkLaunch.IsFailure).IsTrue();
      await Assert.That(darkLaunch.Error.Kind).IsEqualTo(PipelineErrorKind.NotFound);
      await Assert.That(darkLaunch.Error.RetryAfterSeconds).IsNull();
   }
}
