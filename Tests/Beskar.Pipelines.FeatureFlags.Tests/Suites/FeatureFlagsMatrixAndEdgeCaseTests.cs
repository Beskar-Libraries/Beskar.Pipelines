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
using Beskar.Pipelines.FeatureFlags.Attributes;
using Beskar.Pipelines.FeatureFlags.DependencyInjection;
using Beskar.Pipelines.FeatureFlags.Extensions;
using Beskar.Pipelines.FeatureFlags.Options;
using Beskar.Pipelines.FeatureFlags.Stages;
using Beskar.Pipelines.FeatureFlags.Tests.Fixtures;
using Beskar.Pipelines.Localization;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.FeatureFlags.Tests.Suites;

public sealed class FeatureFlagsMatrixAndEdgeCaseTests
{
   [Test]
   [MatrixDataSource]
   public async Task ToFlagContextProjectsEveryIdentitySessionAndLanguageCombination(
      [Matrix(true, false)] bool authenticated,
      [Matrix(true, false)] bool hasTenant,
      [Matrix(true, false)] bool hasTokenId,
      [Matrix(true, false)] bool hasCorrelationId,
      [Matrix(true, false)] bool includeLanguage)
   {
      var transport = new InMemoryTransportContext(correlationId: hasCorrelationId ? "corr-1" : "");
      var ctx = new PipelineContext();
      ctx.Initialize(transport, 0);
      ctx.Language = "de";

      if (authenticated)
      {
         ctx.Principal = new PipelinePrincipal(
            "u-1",
            "User",
            hasTenant ? "t-1" : null,
            [],
            [],
            DateTimeOffset.UtcNow.AddHours(1),
            hasTokenId ? "tok-1" : "");
      }

      var options = new PipelineFeatureFlagOptions
      {
         IncludeLanguageAttribute = includeLanguage
      };

      var flagCtx = ctx.ToFlagContext(options);

      var expectEmpty = !authenticated && !includeLanguage;
      await Assert.That(ReferenceEquals(flagCtx, FlagContext.Empty)).IsEqualTo(expectEmpty);

      if (!expectEmpty)
      {
         await Assert.That(flagCtx.UserId).IsEqualTo(authenticated ? "u-1" : null);
         await Assert.That(flagCtx.TenantId).IsEqualTo(authenticated && hasTenant ? "t-1" : null);

         var expectedSession = authenticated ? ctx.Principal.TokenId : null;

         await Assert.That(flagCtx.SessionId).IsEqualTo(expectedSession);
         await Assert.That(flagCtx.TryGetAttribute("language", out var lang) && lang.SequenceEqual("de")).IsEqualTo(includeLanguage);
      }
   }

   [Test]
   [Arguments("0.9.0", false)]
   [Arguments("1.0.0", false)]
   [Arguments("1.9.9", false)]
   [Arguments("2.0.0", true)]
   [Arguments("2.0.1", true)]
   [Arguments("2.4.1", true)]
   [Arguments("  2.1.0  ", true)]
   [Arguments("3.0.0", true)]
   [Arguments("invalid-ver", false)]
   [Arguments("", false)]
   public async Task SemVerTargetingHeaderMatrixMatchesExactVersionConstraints(string appVersion, bool expectedAllowed)
   {
      var services = new ServiceCollection();
      services.AddBeskarFeatureFlags();
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "ff-semver-matrix-secret-32bytes!")
         .UseFeatureFlags(o => o.AppVersionHeaderName = "X-App-Version")
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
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
               Id = "semver-only",
               Conditions = [FlagCondition.SemVerAtLeast("version", "2.0.0")],
               ServeValue = FlagValue.True
            }
         ]
      });

      var token = auth.IssueToken(new PipelinePrincipal("u-sv", "SV", "acme", [], [], DateTimeOffset.UtcNow.AddHours(1)));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var res = await dispatcher.SendAsync(
         new GatedCheckoutCommand("enterprise"),
         new InMemoryTransportContext()
            .WithMetadata("Authorization", $"Bearer {token}")
            .WithMetadata("X-App-Version", appVersion));

      await Assert.That(res.IsSuccess).IsEqualTo(expectedAllowed);
   }

   [Test]
   [MatrixDataSource]
   public async Task MultiGateAndKillSwitchCombinatorialMatrixEnforcesAllConditions(
      [Matrix(true, false)] bool gateAEnabled,
      [Matrix(true, false)] bool gateBEnabled,
      [Matrix(true, false)] bool killSwitchA,
      [Matrix(true, false)] bool globalKillSwitch)
   {
      var services = new ServiceCollection();
      services.AddBeskarFeatureFlags();
      services
         .AddBeskarPipelines()
         .UseFeatureFlags(o => o.WriteBlockedReasonHeader = true)
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      var store = provider.GetRequiredService<IMutableFlagStore>();

      await store.SetAsync(FlagDefinition.CreateBoolean("gate.a", enabled: gateAEnabled));
      await store.SetAsync(FlagDefinition.CreateBoolean("gate.b", enabled: gateBEnabled));

      if (killSwitchA)
      {
         await store.SetKillSwitchAsync("gate.a", active: true);
      }

      if (globalKillSwitch)
      {
         await store.SetGlobalKillSwitchAsync(active: true);
      }

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
      var transport = new InMemoryTransportContext();
      var res = await dispatcher.SendAsync(new MultiGateCommand(), transport);

      var expectSuccess = gateAEnabled && gateBEnabled && !killSwitchA && !globalKillSwitch;
      await Assert.That(res.IsSuccess).IsEqualTo(expectSuccess);

      if (!expectSuccess)
      {
         await Assert.That(transport.ResponseMetadata.ContainsKey("X-Feature-Gate-Reason")).IsTrue();
      }
   }

   [Test]
   [Arguments(0d, 0, 0)]
   [Arguments(25d, 10, 45)]
   [Arguments(50d, 30, 70)]
   [Arguments(75d, 55, 90)]
   [Arguments(100d, 100, 100)]
   public async Task PercentageRolloutBoundaryMatrixHitsExpectedCohortRange(double pct, int minEnabled, int maxEnabled)
   {
      var store = new InMemoryFlagStore();
      await store.SetAsync(FlagDefinition.CreateBoolean("rollout.half", enabled: true).WithRolloutPercentage(pct));
      var evaluator = new FlagEvaluator(store);

      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "ff-pct-matrix-secret-32-bytes!!!")
         .UseFeatureFlags(evaluator)
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var count = 0;

      for (var i = 0; i < 100; i++)
      {
         var uid = string.Create(CultureInfo.InvariantCulture, $"pct-u-{i}");
         var tok = auth.IssueToken(new PipelinePrincipal(uid, uid, "t1", [], [], DateTimeOffset.UtcNow.AddHours(1)));
         var res = await dispatcher.SendAsync(
            new CustomCodeRolloutQuery(),
            new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {tok}"));

         if (res.IsSuccess)
         {
            count++;
         }
      }

      await Assert.That(count).IsGreaterThanOrEqualTo(minEnabled);
      await Assert.That(count).IsLessThanOrEqualTo(maxEnabled);
   }

   [Test]
   [MatrixDataSource]
   public async Task FeatureGateAttributeAndBuilderOptionsPreserveCustomMetadata(
      [Matrix(true, false)] bool defaultValue,
      [Matrix(PipelineErrorKind.NotFound, PipelineErrorKind.Forbidden, PipelineErrorKind.Unavailable)] PipelineErrorKind kind,
      [Matrix(0, 30)] int retryAfter)
   {
      var attr = new FeatureGateAttribute("my.flag")
      {
         DefaultValue = defaultValue,
         ErrorCode = "my.code",
         ErrorKind = kind,
         RetryAfterSeconds = retryAfter
      };

      await Assert.That(attr.FlagKey).IsEqualTo("my.flag");
      await Assert.That(attr.DefaultValue).IsEqualTo(defaultValue);
      await Assert.That(attr.ErrorCode).IsEqualTo("my.code");
      await Assert.That(attr.ErrorKind).IsEqualTo(kind);
      await Assert.That(attr.RetryAfterSeconds).IsEqualTo(retryAfter);
   }

   [Test]
   public async Task FeatureFlagsBuilderAndStageValidateNullArguments()
   {
      var services = new ServiceCollection();
      var builder = services.AddBeskarPipelines();
      var evaluator = new FlagEvaluator(new InMemoryFlagStore());

      await Assert.That(() => ((IPipelineBuilder)null!).UseFeatureFlags()).Throws<ArgumentNullException>();
      await Assert.That(() => builder.UseFeatureFlags((IFlagEvaluator)null!)).Throws<ArgumentNullException>();
      await Assert.That(() => new FeatureGateStage<DarkLaunchQuery, PipelineResult<string>>(null!, new DictionaryPipelineLocalizer())).Throws<ArgumentNullException>();
      await Assert.That(() => new FeatureGateStage<DarkLaunchQuery, PipelineResult<string>>(evaluator, null!)).Throws<ArgumentNullException>();
      await Assert.That(() => ((PipelineContext)null!).ToFlagContext()).Throws<ArgumentNullException>();
   }

   [Test]
   public async Task AnonymousCorrelationIdAndUntrustedAppVersionHeadersAreHardenedByDefault()
   {
      var anonCtx = new PipelineContext();
      anonCtx.Initialize(
         new InMemoryTransportContext(correlationId: "spoofed-corr-1").WithMetadata("X-App-Version", "2.4.1"),
         0);

      var defaultFlagCtx = anonCtx.ToFlagContext(new PipelineFeatureFlagOptions());
      await Assert.That(ReferenceEquals(defaultFlagCtx, FlagContext.Empty)).IsTrue();
      await Assert.That(defaultFlagCtx.SessionId).IsNull();
      await Assert.That(defaultFlagCtx.AppVersion).IsNull();

      var optInSession = anonCtx.ToFlagContext(new PipelineFeatureFlagOptions
      {
         UseCorrelationIdAsAnonymousSessionId = true,
         AppVersionHeaderName = "X-App-Version"
      });
      await Assert.That(optInSession.SessionId).IsEqualTo("spoofed-corr-1");
      await Assert.That(optInSession.AppVersion).IsEqualTo("2.4.1");

      var versionOptions = new PipelineFeatureFlagOptions { AppVersionHeaderName = "X-App-Version" };

      string[] rejectedVersions =
      [
         new string('1', 65),
         "2.0.0\r\nX-Injected: 1",
         "2.0.0;drop",
         "2.0.0/extra",
         "2.0.0 beta",
         "\t2.0.0"
      ];

      for (var i = 0; i < rejectedVersions.Length; i++)
      {
         var badCtx = new PipelineContext();
         badCtx.Initialize(new InMemoryTransportContext().WithMetadata("X-App-Version", rejectedVersions[i]), 0);
         var badFlagCtx = badCtx.ToFlagContext(versionOptions);
         await Assert.That(badFlagCtx.AppVersion).IsNull();
      }

      var prereleaseCtx = new PipelineContext();
      prereleaseCtx.Initialize(new InMemoryTransportContext().WithMetadata("X-App-Version", " 2.4.1-rc.1+build.42 "), 0);
      var prereleaseFlagCtx = prereleaseCtx.ToFlagContext(versionOptions);
      await Assert.That(prereleaseFlagCtx.AppVersion).IsEqualTo("2.4.1-rc.1+build.42");
   }
}
