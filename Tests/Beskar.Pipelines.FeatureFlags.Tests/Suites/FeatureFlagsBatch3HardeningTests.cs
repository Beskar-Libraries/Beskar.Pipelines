using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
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

public sealed class FeatureFlagsBatch3HardeningTests
{
   [Test]
   public async Task FeatureGateStageReEvaluatesWithFullContextWhenSnapshotMutatesDuringFastPath()
   {
      var store = new InMemoryFlagStore();
      await store.SetAsync(FlagDefinition.CreateBoolean("checkout.v2", enabled: true));

      var innerEvaluator = new FlagEvaluator(store);
      var tornEvaluator = new TornSnapshotFlagEvaluator(
         innerEvaluator,
         () =>
         {
            var targeted = FlagDefinition.CreateBoolean("checkout.v2", enabled: true)
               .WithFallthroughValue(FlagValue.False)
               .WithRules([
                  new FlagRule
                  {
                     Id = "vip-only",
                     Conditions = [FlagCondition.Equal("userId", "vip-user")],
                     ServeValue = FlagValue.True
                  }
               ]);

            store.SetAsync(targeted).GetAwaiter().GetResult();
         });

      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseHmacAuthentication(o => o.SecretKey = "ff-torn-snapshot-secret-key-32by")
         .UseFeatureFlags(tornEvaluator)
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var vipToken = auth.IssueToken(new PipelinePrincipal("vip-user", "VIP", "t-1", [], [], DateTimeOffset.UtcNow.AddHours(1)));
      var regularToken = auth.IssueToken(new PipelinePrincipal("regular-user", "Reg", "t-1", [], [], DateTimeOffset.UtcNow.AddHours(1)));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var vipRes = await dispatcher.SendAsync(
         new GatedCheckoutCommand("pro"),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {vipToken}"));

      var regularRes = await dispatcher.SendAsync(
         new GatedCheckoutCommand("pro"),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {regularToken}"));

      await Assert.That(vipRes.IsSuccess).IsTrue();
      await Assert.That(tornEvaluator.TotalEvaluateBoolCalls).IsEqualTo(3);
      await Assert.That(regularRes.Error.Kind).IsEqualTo(PipelineErrorKind.Unavailable);
   }

   [Test]
   public async Task FeatureGateStageEvaluatesMultipleGatesInDeterministicOrderByPriorityThenFlagKey()
   {
      var store = new InMemoryFlagStore();
      await store.SetAsync(FlagDefinition.CreateBoolean("z.flag", enabled: false));
      await store.SetAsync(FlagDefinition.CreateBoolean("a.flag", enabled: false));
      await store.SetAsync(FlagDefinition.CreateBoolean("b.flag", enabled: false));

      var evaluator = new FlagEvaluator(store);
      var blockedKeys = new List<string>();
      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseFeatureFlags(evaluator, o => o.OnGateBlocked = (key, _, _) => blockedKeys.Add(key))
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      await dispatcher.SendAsync(new OrderedMultiGateCommand(), new InMemoryTransportContext());
      await store.SetAsync(FlagDefinition.CreateBoolean("b.flag", enabled: true));
      await dispatcher.SendAsync(new OrderedMultiGateCommand(), new InMemoryTransportContext());
      await store.SetAsync(FlagDefinition.CreateBoolean("z.flag", enabled: true));
      await dispatcher.SendAsync(new OrderedMultiGateCommand(), new InMemoryTransportContext());
      await store.SetAsync(FlagDefinition.CreateBoolean("a.flag", enabled: true));
      var allowed = await dispatcher.SendAsync(new OrderedMultiGateCommand(), new InMemoryTransportContext());

      await Assert.That(blockedKeys.SequenceEqual(["b.flag", "z.flag", "a.flag"])).IsTrue();
      await Assert.That(allowed.IsSuccess).IsTrue();
   }

   [Test]
   public async Task FeatureGateStageShieldsThrowingOnGateBlockedCallback()
   {
      var store = new InMemoryFlagStore();
      await store.SetAsync(FlagDefinition.CreateBoolean("dark.feature", enabled: false));

      var evaluator = new FlagEvaluator(store);
      var callbackCalls = 0;
      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseFeatureFlags(evaluator, o =>
         {
            o.OnGateBlocked = (_, _, _) =>
            {
               callbackCalls++;
               throw new InvalidOperationException("observer-boom");
            };
         })
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var res = await dispatcher.SendAsync(new DarkLaunchQuery(), new InMemoryTransportContext());

      await Assert.That(callbackCalls).IsEqualTo(1);
      await Assert.That(res.IsFailure).IsTrue();
      await Assert.That(res.Error.Kind).IsEqualTo(PipelineErrorKind.NotFound);
   }

   [Test]
   public async Task FeatureFlagOptionsRejectsInvalidHeaderNameAndAnonymousPrincipalSkipsTenantId()
   {
      var options = new PipelineFeatureFlagOptions();

      await Assert.That(() => options.BlockedReasonHeaderName = "X-Bad\r\nHeader")
         .Throws<ArgumentException>();

      options.BlockedReasonHeaderName = string.Empty;
      await Assert.That(options.BlockedReasonHeaderName).IsEqualTo(string.Empty);

      var context = new PipelineContext();
      context.Initialize(new InMemoryTransportContext(correlationId: "anon-corr-1"), 0);
      context.Principal = PipelinePrincipal.Anonymous;

      var flagCtx = context.ToFlagContext();

      await Assert.That(flagCtx.TenantId).IsNull();
      await Assert.That(flagCtx.SessionId).IsNull();
      await Assert.That(ReferenceEquals(flagCtx, FlagContext.Empty)).IsTrue();
   }
}
