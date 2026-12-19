using System.Text;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.DependencyInjection;
using Beskar.Pipelines.Tests.Fixtures;
using Beskar.Pipelines.Transports;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class ScopedStagesStreamsAndFormsTests
{
   [Test]
   public async Task ScopedStageSharesExactScopedDependencyWithHandlerAndCommitsOrRollsBack()
   {
      var services = new ServiceCollection();
      services.AddScoped<ScopedDbSession>();
      services.AddBeskarPipelines().AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      Guid scope1Id;

      await using (var scope1 = provider.CreateAsyncScope())
      {
         var session1 = scope1.ServiceProvider.GetRequiredService<ScopedDbSession>();
         var dispatcher1 = scope1.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
         var ctx = dispatcher1.RentContext(new InMemoryTransportContext());

         try
         {
            var res = await dispatcher1.SendAsync(new TestUnitOfWorkCommand(ShouldFail: false), ctx);

            await Assert.That(res.IsSuccess).IsTrue();
            await Assert.That(res.Value).IsEqualTo(session1.InstanceId);
            await Assert.That(session1.TransactionStarted).IsTrue();
            await Assert.That(session1.Committed).IsTrue();
            await Assert.That(session1.RolledBack).IsFalse();
            await Assert.That(ctx.TryGetItem<bool>("SameScopeAsRequestServices", out var same) && same).IsTrue();

            scope1Id = session1.InstanceId;
         }
         finally
         {
            dispatcher1.ReturnContext(ctx);
         }

         await Assert.That(ctx.RequestServices).IsNull();
      }

      await using (var scope2 = provider.CreateAsyncScope())
      {
         var session2 = scope2.ServiceProvider.GetRequiredService<ScopedDbSession>();
         var dispatcher2 = scope2.ServiceProvider.GetRequiredService<IPipelineDispatcher>();
         var res = await dispatcher2.SendAsync(new TestUnitOfWorkCommand(ShouldFail: true), new InMemoryTransportContext());

         await Assert.That(res.Error.Kind).IsEqualTo(PipelineErrorKind.Conflict);
         await Assert.That(session2.InstanceId).IsNotEqualTo(scope1Id);
         await Assert.That(session2.TransactionStarted).IsTrue();
         await Assert.That(session2.Committed).IsFalse();
         await Assert.That(session2.RolledBack).IsTrue();
      }
   }

   [Test]
   [Arguments("missing", PipelineErrorKind.Unauthorized, "auth.unauthorized")]
   [Arguments("invalid", PipelineErrorKind.Unauthorized, "auth.invalid_token")]
   [Arguments("wrong-role", PipelineErrorKind.Forbidden, "auth.forbidden")]
   [Arguments("wrong-scope", PipelineErrorKind.Forbidden, "auth.forbidden")]
   public async Task AuthorizedStreamQueryRejectsUnauthenticatedAndForbiddenCallersBeforeYielding(
      string authMode,
      PipelineErrorKind expectedKind,
      string expectedCode)
   {
      var clock = new ManualTimeProvider();
      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseTimeProvider(clock)
         .UseHmacAuthentication(o => o.SecretKey = "stream-auth-test-secret-32bytes!")
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var exp = clock.GetUtcNow().AddHours(1);
      var transport = new InMemoryTransportContext();

      switch (authMode)
      {
         case "invalid":
            transport.WithMetadata("Authorization", "Bearer bad.sig");
            break;

         case "wrong-role":
            transport.WithMetadata("Authorization", $"Bearer {auth.IssueToken(new PipelinePrincipal("u1", "U", "t1", ["member"], ["events:read"], exp))}");
            break;

         case "wrong-scope":
            transport.WithMetadata("Authorization", $"Bearer {auth.IssueToken(new PipelinePrincipal("u1", "U", "t1", ["admin"], ["orders:read"], exp))}");
            break;
      }

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      PipelineAuthorizationException? caught = null;

      try
      {
         await foreach (var _ in dispatcher.StreamAsync(new TestAuthorizedStreamQuery(3), transport))
         {
         }
      }
      catch (PipelineAuthorizationException ex)
      {
         caught = ex;
      }

      await Assert.That(caught).IsNotNull();
      await Assert.That(caught!.Error.Kind).IsEqualTo(expectedKind);
      await Assert.That(caught.Error.Code).IsEqualTo(expectedCode);
   }

   [Test]
   public async Task AuthorizedAndAllowAnonymousStreamQueriesDeliverExpectedItems()
   {
      var clock = new ManualTimeProvider();
      var services = new ServiceCollection();
      services
         .AddBeskarPipelines()
         .UseTimeProvider(clock)
         .UseHmacAuthentication(o => o.SecretKey = "stream-ok-test-secret-32-bytes!!")
         .AddGeneratedPipelineHandlers();

      await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
      {
         ValidateOnBuild = true,
         ValidateScopes = true
      });

      var auth = provider.GetRequiredService<ITokenAuthenticator>();
      var token = auth.IssueToken(new PipelinePrincipal("u-stream", "S", "t1", ["admin"], ["events:read"], clock.GetUtcNow().AddHours(1)));

      await using var scope = provider.CreateAsyncScope();
      var dispatcher = scope.ServiceProvider.GetRequiredService<IPipelineDispatcher>();

      var received = new List<string>();

      await foreach (var item in dispatcher.StreamAsync(
         new TestAuthorizedStreamQuery(2),
         new InMemoryTransportContext().WithMetadata("Authorization", $"Bearer {token}")))
      {
         received.Add(item);
      }

      await Assert.That(received.SequenceEqual(["u-stream:1:True", "u-stream:2:True"])).IsTrue();

      var anonItems = new List<int>();

      await foreach (var n in dispatcher.StreamAsync(new TestAllowAnonStreamQuery(3), new InMemoryTransportContext()))
      {
         anonItems.Add(n);
      }

      await Assert.That(anonItems.SequenceEqual([1, 2, 3])).IsTrue();
   }

   [Test]
   public async Task InMemoryTransportSupportsFormFieldsUploadedFilesAndResetsCleanly()
   {
      var payload = Encoding.UTF8.GetBytes("hello-multipart");
      var file = new FormFilePart("avatar", "me.txt", "text/plain", payload.Length, () => new MemoryStream(payload));
      var transport = new InMemoryTransportContext();

      await Assert.That(transport.TryGetFeature<IFormTransport>(out _)).IsFalse();

      transport.WithFormField("name", "Din").WithFormFile(file);

      await Assert.That(transport.TryGetFeature<IFormTransport>(out var form)).IsTrue();
      await Assert.That(form!.TryGetFormField("NAME", out var name) && name == "Din").IsTrue();
      await Assert.That(form.TryGetFormField("missing", out _)).IsFalse();
      await Assert.That(form.Files.Count).IsEqualTo(1);
      await Assert.That(form.Files[0].FileName).IsEqualTo("me.txt");

      using (var stream = form.Files[0].OpenReadStream())
      using (var reader = new StreamReader(stream))
      {
         await Assert.That(await reader.ReadToEndAsync()).IsEqualTo("hello-multipart");
      }

      transport.Reset();

      await Assert.That(transport.TryGetFeature<IFormTransport>(out _)).IsFalse();
      await Assert.That(() => new FormFilePart(" ", "a.txt", "text/plain", 0, () => Stream.Null)).Throws<ArgumentException>();
      await Assert.That(() => new FormFilePart("f", "a.txt", "text/plain", 0, null!)).Throws<ArgumentNullException>();
   }
}
