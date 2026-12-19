using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class TransportAndPipeStreamingTests
{
   [Test]
   public async Task PipeStreamingThroughInMemoryTransportCopiesBytesZeroCopy()
   {
      var services = new ServiceCollection();
      services.AddBeskarPipelines().AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var inputPipe = new Pipe();
      var outputPipe = new Pipe();
      var payload = Encoding.UTF8.GetBytes("beskar-zero-copy-pipe-payload");

      await inputPipe.Writer.WriteAsync(payload);
      await inputPipe.Writer.CompleteAsync();

      var transport = new InMemoryTransportContext()
         .WithInputPipe(inputPipe.Reader, "application/octet-stream", payload.Length)
         .WithOutputPipe(outputPipe.Writer);

      var result = await dispatcher.SendAsync(new TestPipeCommand(), transport);
      var readOut = await outputPipe.Reader.ReadAsync();
      var echoed = readOut.Buffer.ToArray();
      outputPipe.Reader.AdvanceTo(readOut.Buffer.End);

      await Assert.That(result.IsSuccess).IsTrue();
      await Assert.That(result.Value).IsEqualTo(payload.Length);
      await Assert.That(transport.ResponseContentType).IsEqualTo("application/octet-stream");
      await Assert.That(echoed.AsSpan().SequenceEqual(payload)).IsTrue();

      transport.Reset();

      await Assert.That(transport.TryGetFeature<IInputPipeTransport>(out _)).IsFalse();
      await Assert.That(transport.TryGetFeature<IOutputPipeTransport>(out _)).IsFalse();
   }

   [Test]
   public async Task WebSocketTransportSupportsHeadersPipesAndPushFrames()
   {
      var services = new ServiceCollection();
      services.AddBeskarPipelines().AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider();
      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var pushedEvents = new List<string>();
      var inputPipe = new Pipe();
      var outputPipe = new Pipe();
      var payload = Encoding.UTF8.GetBytes("ws-binary-frame");

      await inputPipe.Writer.WriteAsync(payload);
      await inputPipe.Writer.CompleteAsync();

      var ws = new WebSocketTransportContext(
         "10.0.0.5",
         "ws-corr-1",
         (name, _, _) =>
         {
            pushedEvents.Add(name);
            return ValueTask.CompletedTask;
         })
         .WithHeader("Accept-Language", "de")
         .WithInputPipe(inputPipe.Reader)
         .WithOutputPipe(outputPipe.Writer);

      var result = await dispatcher.SendAsync(new TestPipeCommand(), ws);
      await ws.PushAsync("progress", Encoding.UTF8.GetBytes("100%"));

      await Assert.That(result.IsSuccess).IsTrue();
      await Assert.That(result.Value).IsEqualTo(payload.Length);
      await Assert.That(ws.TransportName).IsEqualTo("websocket");
      await Assert.That(ws.TryGetFeature<ICookieTransport>(out _)).IsFalse();
      await Assert.That(ws.PushedFrames.Count).IsEqualTo(0);
      await Assert.That(pushedEvents.SequenceEqual(["progress"])).IsTrue();

      var recordingWs = new WebSocketTransportContext(
         "10.0.0.5",
         "ws-corr-2",
         (name, _, _) =>
         {
            pushedEvents.Add(name);
            return ValueTask.CompletedTask;
         },
         recordPushedFrames: true);

      await recordingWs.PushAsync("progress-rec", Encoding.UTF8.GetBytes("100%"));
      await Assert.That(recordingWs.PushedFrames.Count).IsEqualTo(1);

      recordingWs.Reset();
      await Assert.That(recordingWs.PushedFrames.Count).IsEqualTo(0);

      ws.Reset();

      await Assert.That(ws.PushedFrames.Count).IsEqualTo(0);
      await Assert.That(ws.TryGetFeature<IInputPipeTransport>(out _)).IsFalse();
   }

   [Test]
   public async Task InMemoryTransportRecordsCookiesAndPushFrames()
   {
      var transport = new InMemoryTransportContext();

      transport.SetCookie("sid", "abc", CookieSpec.SecureSession(TimeSpan.FromMinutes(30)));
      transport.DeleteCookie("old_sid");
      await transport.PushAsync("tick", Encoding.UTF8.GetBytes("1"));

      await Assert.That(transport.ResponseCookies.Count).IsEqualTo(1);
      await Assert.That(transport.ResponseCookies[0].Name).IsEqualTo("sid");
      await Assert.That(transport.DeletedCookies.SequenceEqual(["old_sid"])).IsTrue();
      await Assert.That(transport.PushedFrames.Count).IsEqualTo(1);
   }
}
