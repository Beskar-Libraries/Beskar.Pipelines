using System.Buffers;
using System.Globalization;
using System.Text;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Memory.Extensions;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Mqtt.Bridge;
using Beskar.Pipelines.Mqtt.DependencyInjection;
using Beskar.Pipelines.Mqtt.Internal;
using Beskar.Pipelines.Mqtt.Options;
using Beskar.Pipelines.Mqtt.Revocation;
using Beskar.Pipelines.Mqtt.Security;
using Beskar.Pipelines.Mqtt.Serialization;
using Beskar.Pipelines.Mqtt.Server;
using Beskar.Pipelines.Mqtt.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Mqtt.Tests.Suites;

public sealed class MqttSecurityAndHelperMatrixTests
{
   [Test]
   [Arguments("beskar/pipelines", "beskar/pipelines")]
   [Arguments("/beskar/pipelines/", "beskar/pipelines")]
   [Arguments("///a/b/c///", "a/b/c")]
   [Arguments("single", "single")]
   public async Task NormalizePrefixAcceptsAndTrimsValidPrefixes(string input, string expected)
   {
      await Assert.That(MqttPipelineSignature.NormalizePrefix(input, "p")).IsEqualTo(expected);
   }

   [Test]
   [Arguments("")]
   [Arguments("   ")]
   [Arguments("///")]
   [Arguments("a/+/b")]
   [Arguments("a/#")]
   [Arguments("a/\0b")]
   [Arguments("a/\rb")]
   [Arguments("a/\nb")]
   [Arguments("a/\tb")]
   public async Task NormalizePrefixRejectsInvalidAndWildcardPrefixes(string bad)
   {
      await Assert.That(() => MqttPipelineSignature.NormalizePrefix(bad, "p")).Throws<ArgumentException>();
   }

   [Test]
   [Arguments("a/b", true, false)]
   [Arguments("a/b", false, true)]
   [Arguments("a+b", true, true)]
   [Arguments("a#b", true, true)]
   [Arguments("a\0b", true, true)]
   [Arguments("a\u0007b", true, true)]
   [Arguments("a_b-c.1", false, false)]
   public async Task ContainsInvalidTopicCharsEnforcesAllowSlashAndControlGuards(string value, bool allowSlash, bool expectedInvalid)
   {
      await Assert.That(MqttPipelineSignature.ContainsInvalidTopicChars(value.AsSpan(), allowSlash)).IsEqualTo(expectedInvalid);
   }

   [Test]
   [MatrixDataSource]
   public async Task TopicBoundHmacSignatureVerifiesAcrossPayloadAndTopicSizeBoundaries(
      [Matrix(1, 32, 256, 300)] int topicLen,
      [Matrix(0, 1, 255, 511, 512, 513, 1024)] int payloadLen)
   {
      var key = Encoding.UTF8.GetBytes("size-boundary-hmac-secret-32byte");
      var topic = new string('t', topicLen);
      var topicUtf8 = Encoding.UTF8.GetBytes(topic);
      var payload = new byte[payloadLen];
      Array.Fill(payload, (byte)0x42);

      var sig = new byte[MqttPipelineSignature.SignatureUtf8Length];
      MqttPipelineSignature.WriteSignatureUtf8(topicUtf8, payload, key, sig);

      await Assert.That(MqttPipelineSignature.VerifySignature(topic.AsSpan(), payload, sig, key)).IsTrue();

      var flipped = (byte[])sig.Clone();
      flipped[10] = flipped[10] == (byte)'a' ? (byte)'b' : (byte)'a';
      await Assert.That(MqttPipelineSignature.VerifySignature(topic.AsSpan(), payload, flipped, key)).IsFalse();

      var upper = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(sig).ToUpperInvariant());
      await Assert.That(MqttPipelineSignature.VerifySignature(topic.AsSpan(), payload, upper, key)).IsFalse();
   }

   [Test]
   [Arguments("tok123", true)]
   [Arguments("tok_A-Z.09", true)]
   [Arguments("~prefixed", false)]
   [Arguments("with/slash", false)]
   [Arguments("with+plus", false)]
   [Arguments("with#hash", false)]
   [Arguments("with space", false)]
   [Arguments("unicode-日本語", false)]
   [Arguments("ctrl\nchar", false)]
   public async Task EncodeTopicSegmentPreservesPlainSafeAndBase64UrlEncodesUnsafe(string tokenId, bool expectedPlain)
   {
      var encoded = MqttTokenRevocationSync.EncodeTopicSegment(tokenId);

      if (expectedPlain)
      {
         await Assert.That(encoded).IsEqualTo(tokenId);
      }
      else
      {
         await Assert.That(encoded.StartsWith("~", StringComparison.Ordinal)).IsTrue();
         await Assert.That(encoded).IsNotEqualTo(tokenId);
         await Assert.That(MqttPipelineSignature.ContainsInvalidTopicChars(encoded.AsSpan(), allowSlash: false)).IsFalse();
      }
   }

   [Test]
   [Arguments("x-beskar-signature", "x-beskar-signature", true)]
   [Arguments("X-BESKAR-SIGNATURE", "x-beskar-signature", true)]
   [Arguments("x-Beskar-Signature", "X-BESKAR-SIGNATURE", true)]
   [Arguments("x-other", "x-beskar-signature", false)]
   [Arguments("x-beskar-signature", "x-beskar-signaturf", false)]
   [Arguments("x-beskar-signature", "", false)]
   public async Task SequenceEqualsAsciiIgnoreCaseHandlesMultiSegmentSequencesAndCasing(
      string headerKey,
      string lookupKey,
      bool expectedMatch)
   {
      var keyBytes = Encoding.UTF8.GetBytes(headerKey);
      var lookupBytes = Encoding.UTF8.GetBytes(lookupKey);

      var singleMatch = MqttPipelineSignature.SequenceEqualsAsciiIgnoreCase(new ReadOnlySequence<byte>(keyBytes), lookupBytes);
      await Assert.That(singleMatch).IsEqualTo(expectedMatch);

      var split = Math.Max(1, keyBytes.Length / 2);
      var seg1 = new ByteSequenceSegment(keyBytes.AsMemory(0, split));
      var seg2 = seg1.Append(keyBytes.AsMemory(split));
      var multiSeq = new ReadOnlySequence<byte>(seg1, 0, seg2, seg2.Memory.Length);

      var multiMatch = MqttPipelineSignature.SequenceEqualsAsciiIgnoreCase(multiSeq, lookupBytes);
      await Assert.That(multiMatch).IsEqualTo(expectedMatch);
   }

   [Test]
   [Arguments("[]")]
   [Arguments("123")]
   [Arguments("\"str\"")]
   [Arguments("{}")]
   [Arguments("{\"tid\":\"\"}")]
   [Arguments("{\"tid\":\"tok-fuzz\"}")]
   [Arguments("{\"exp\":4102444800}")]
   [Arguments("{\"tid\":123,\"exp\":4102444800}")]
   [Arguments("{\"tid\":\"tok-fuzz\",\"exp\":\"notnum\"}")]
   [Arguments("{\"tid\":\"tok-fuzz\",\"exp\":4102444800.5}")]
   [Arguments("{\"tid\":\"tok-fuzz\",\"exp\":99999999999999999}")]
   [Arguments("{\"tid\":\"tok-fuzz\",\"exp\":-99999999999999999}")]
   [Arguments("{\"tid\":{\"inner\":\"tok-fuzz\"},\"exp\":4102444800}")]
   [Arguments("{\"tid\":\"tok-fuzz\",\"exp\":{\"inner\":4102444800}}")]
   [Arguments("{\"tid\":\"tok-fuzz\"")]
   public async Task RevocationSyncRejectsMalformedPayloadFuzzMatrix(string badJson)
   {
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-fuzz-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var pub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var sub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await pub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("fp").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await sub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("fs").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var rejected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
         await using var sync = new MqttTokenRevocationSync(
            sub,
            options: new MqttPipelineOptions
            {
               NodeId = "node-fuzz",
               OnRejectedMessage = (_, reason) => rejected.TrySetResult(reason)
            },
            timeProvider: clock);

         await sync.StartAsync();

         await pub.PublishAsync(new PublishOptions(64)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/pipelines/revocations/tok-fuzz"),
            Payload = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(badJson)),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         });

         await rejected.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await Assert.That(sync.TotalRejected).IsEqualTo(1);
         await Assert.That(sync.IsRevoked("tok-fuzz")).IsFalse();
      }
      finally
      {
         await sub.DisconnectAsync(new DisconnectOptions());
         await pub.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task RevocationSyncValidPayloadWithExtraUnknownPropertiesAppliesCleanlyAndHandlesBackgroundError()
   {
      var clock = new MqttTestClock();
      var endPoint = new MemoryEndPoint($"beskar-pipe-extra-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      using var gov = new MqttPipelineServerGovernance(broker, "governance-blocks-unsigned-key!!");
      var pub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var sub = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));

      await pub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("ep").WithProtocolVersion(MqttProtocolVersion.V50).Build());
      await sub.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("es").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var bgError = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
         using var unsignedSync = new MqttTokenRevocationSync(
            pub,
            options: new MqttPipelineOptions
            {
               NodeId = "unsigned-node",
               OnBackgroundPublishError = (_, ex) => bgError.TrySetResult(ex)
            },
            timeProvider: clock);

         unsignedSync.Revoke("tok-blocked", clock.GetUtcNow().AddHours(1));
         await unsignedSync.FlushAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

         var ex = await bgError.Task.WaitAsync(TimeSpan.FromSeconds(5));
         await Assert.That(ex).IsTypeOf<InvalidOperationException>();
         await Assert.That(unsignedSync.TotalPublishFailures).IsEqualTo(1);

         gov.Dispose();

         var syncSub = new MqttTokenRevocationSync(sub, options: new MqttPipelineOptions { NodeId = "node-extra" }, timeProvider: clock);
         await syncSub.StartAsync();

         var expUnix = clock.GetUtcNow().AddHours(1).ToUnixTimeSeconds();
         var jsonWithExtras = string.Create(CultureInfo.InvariantCulture, $"{{\"extra\":{{\"nested\":[1,2]}},\"tid\":\"tok-extra\",\"exp\":{expUnix},\"other\":\"x\"}}");

         await pub.PublishAsync(new PublishOptions(128)
         {
            TopicUtf8Bytes = Encoding.UTF8.GetBytes("beskar/pipelines/revocations/tok-extra"),
            Payload = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(jsonWithExtras)),
            QualityOfService = QualityOfServiceType.AtLeastOnce
         });

         using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

         while (!syncSub.IsRevoked("tok-extra") && !waitCts.IsCancellationRequested)
         {
            await Task.Delay(5, waitCts.Token);
         }

         await Assert.That(syncSub.IsRevoked("tok-extra")).IsTrue();
         syncSub.Dispose();
      }
      finally
      {
         await sub.DisconnectAsync(new DisconnectOptions());
         await pub.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   public async Task ExternalEventBridgeHandlesOversizedHeaderValuesAndThrowsOnBrokerRejection()
   {
      var endPoint = new MemoryEndPoint($"beskar-pipe-longhdr-{Guid.NewGuid():N}");

      var broker = MqttServerFactory.CreateBuilder()
         .UseMemory(endPoint)
         .WithDefaultClientIdGenerator()
         .Build();

      await broker.StartAsync();

      var client = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      await client.ConnectAsync(new ConnectOptionsBuilder(endPoint).WithClientId("lh-c").WithProtocolVersion(MqttProtocolVersion.V50).Build());

      try
      {
         var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);
         using var bridge = new MqttExternalEventBridge(client, serializer, new MqttPipelineOptions { NodeId = "n-lh" });

         var ctx = new PipelineContext();
         ctx.Initialize(new InMemoryTransportContext(correlationId: new string('c', 300)), 0);
         ctx.Principal = new PipelinePrincipal(new string('u', 300), "U", new string('t', 300), [], [], DateTimeOffset.UtcNow.AddHours(1));

         await bridge.PublishAsync("orders/created", new MqttTestEvent("BIG-HDR", 1m), ctx);
         await Assert.That(bridge.TotalPublished).IsEqualTo(1);

         using var gov = new MqttPipelineServerGovernance(broker, "block-bridge-secret-32-bytes!!!!");
         await Assert.That(async () => await bridge.PublishAsync("orders/created", new MqttTestEvent("BLOCKED", 1m), ctx))
            .Throws<InvalidOperationException>();
      }
      finally
      {
         await client.DisconnectAsync(new DisconnectOptions());
         await broker.StopAsync();
      }
   }

   [Test]
   [Arguments("event-bridge-ctx")]
   [Arguments("event-bridge-serializer")]
   [Arguments("revocation-only")]
   [Arguments("cluster-ctx")]
   [Arguments("cluster-serializer")]
   public async Task MqttPipelineBuilderExtensionsAllOverloadsWireUnderStrictDiValidation(string mode)
   {
      var client = MqttClientFactory.Create(new MemoryNetworkClient(new MemoryTransportOptions()));
      var serializer = new JsonContextMqttEventSerializer(MqttTestJsonContext.Default);
      var services = new ServiceCollection();
      var builder = services.AddBeskarPipelines();

      switch (mode)
      {
         case "event-bridge-ctx":
            builder.UseMqttEventBridge(client, MqttTestJsonContext.Default, o => o.NodeId = "n1");
            break;

         case "event-bridge-serializer":
            builder.UseMqttEventBridge(client, serializer, o => o.NodeId = "n1");
            break;

         case "revocation-only":
            builder.UseMqttTokenRevocationSync(client, o => o.NodeId = "n1");
            break;

         case "cluster-ctx":
            builder.UseMqttCluster(client, MqttTestJsonContext.Default, o => o.NodeId = "n1");
            break;

         case "cluster-serializer":
            builder.UseMqttCluster(client, serializer, o => o.NodeId = "n1");
            break;
      }

      builder.AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      if (mode is "event-bridge-ctx" or "event-bridge-serializer" or "cluster-ctx" or "cluster-serializer")
      {
         await Assert.That(provider.GetRequiredService<IExternalEventBridge>()).IsTypeOf<MqttExternalEventBridge>();
         await Assert.That(provider.GetRequiredService<MqttEventSubscriber>()).IsNotNull();
      }

      if (mode is "revocation-only" or "cluster-ctx" or "cluster-serializer")
      {
         await Assert.That(provider.GetRequiredService<ITokenRevocationStore>()).IsTypeOf<MqttTokenRevocationSync>();
      }
   }

   [Test]
   [Arguments(16, 10)]
   [Arguments(32, 128)]
   [Arguments(64, 2048)]
   public async Task PooledByteBufferWriterHandlesGetMemoryAndSequentialAdvances(int initialCap, int totalBytes)
   {
      using var writer = new PooledByteBufferWriter(initialCap);
      var remaining = totalBytes;
      byte fill = 1;

      while (remaining > 0)
      {
         var chunk = Math.Min(remaining, 37);
         var mem = writer.GetMemory(chunk);
         mem.Span[..chunk].Fill(fill++);
         writer.Advance(chunk);
         remaining -= chunk;
      }

      await Assert.That(writer.WrittenSpan.Length).IsEqualTo(totalBytes);
      await Assert.That(writer.WrittenMemory.Length).IsEqualTo(totalBytes);
   }
}
