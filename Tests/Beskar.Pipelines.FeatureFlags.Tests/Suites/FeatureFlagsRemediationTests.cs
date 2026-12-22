using Beskar.FeatureFlags.Contracts.Models;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.FeatureFlags.Extensions;
using Beskar.Pipelines.FeatureFlags.Options;
using Beskar.Pipelines.Transports;

namespace Beskar.Pipelines.FeatureFlags.Tests.Suites;

public sealed class FeatureFlagsRemediationTests
{
   [Test]
   public async Task EmptyEnvironmentAndRegionPreserveFlagContextEmptyFastPath()
   {
      var ctx = new PipelineContext();
      ctx.Initialize(new InMemoryTransportContext(correlationId: string.Empty), 0);

      var projected = ctx.ToFlagContext(new PipelineFeatureFlagOptions
      {
         Environment = string.Empty,
         Region = string.Empty
      });

      await Assert.That(ReferenceEquals(projected, FlagContext.Empty)).IsTrue();
   }
}
