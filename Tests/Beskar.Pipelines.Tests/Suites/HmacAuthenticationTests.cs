using System.Globalization;
using Beskar.Pipelines.Auth;
using Beskar.Pipelines.Contracts.Models;
using Beskar.Pipelines.Tests.Fixtures;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class HmacAuthenticationTests
{
   [Test]
   public async Task IssueAndAuthenticateValidTokenReturnsExpectedPrincipal()
   {
      var clock = new ManualTimeProvider();
      using var auth = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = "primary-signing-secret-32-bytes!!" },
         clock);

      var original = new PipelinePrincipal(
         "user-1",
         "Din Djarin",
         "tenant-eu",
         ["admin", "member"],
         ["orders:write", "orders:read"],
         clock.GetUtcNow().AddHours(1),
         "tok-1");

      var token = auth.IssueToken(original);
      var ok = auth.TryAuthenticate(token, out var resolved);

      await Assert.That(ok).IsTrue();
      await Assert.That(resolved).IsNotNull();
      await Assert.That(resolved!.UserId).IsEqualTo("user-1");
      await Assert.That(resolved.DisplayName).IsEqualTo("Din Djarin");
      await Assert.That(resolved.TenantId).IsEqualTo("tenant-eu");
      await Assert.That(resolved.TokenId).IsEqualTo("tok-1");
      await Assert.That(resolved.PartitionKey).IsEqualTo("t:9:tenant-eu|u:6:user-1");
      await Assert.That(resolved.HasRole("admin")).IsTrue();
      await Assert.That(resolved.HasAllScopes(["orders:write", "orders:read"])).IsTrue();
   }

   [Test]
   public async Task TamperedTokenIsRejected()
   {
      var clock = new ManualTimeProvider();
      using var auth = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = "primary-signing-secret-32-bytes!!" },
         clock);

      var token = auth.IssueToken(new PipelinePrincipal("u1", "A", null, [], [], clock.GetUtcNow().AddHours(1)));
      var tampered = token[..^1] + (token[^1] == 'A' ? 'B' : 'A');

      var ok = auth.TryAuthenticate(tampered, out var principal);

      await Assert.That(ok).IsFalse();
      await Assert.That(principal).IsNull();
   }

   [Test]
   public async Task ExpiredTokenIsRejectedEvenWhenPreviouslyCached()
   {
      var clock = new ManualTimeProvider();
      using var auth = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = "primary-signing-secret-32-bytes!!", EnableVerifiedTokenCache = true },
         clock);

      var token = auth.IssueToken(new PipelinePrincipal("u1", "A", null, [], [], clock.GetUtcNow().AddMinutes(10)));

      await Assert.That(auth.TryAuthenticate(token, out _)).IsTrue();

      clock.Advance(TimeSpan.FromMinutes(11));

      await Assert.That(auth.TryAuthenticate(token, out _)).IsFalse();
   }

   [Test]
   public async Task KeyRotationAcceptsPreviousKeyTokensAndIssuesWithCurrentKey()
   {
      var clock = new ManualTimeProvider();
      const string oldKey = "old-signing-secret-32-bytes-key!!";
      const string newKey = "new-signing-secret-32-bytes-key!!";

      using var oldAuth = new HmacSessionAuthenticator(new HmacAuthOptions { SecretKey = oldKey }, clock);
      using var rotatedAuth = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = newKey, PreviousSecretKeys = [oldKey] },
         clock);

      var oldToken = oldAuth.IssueToken(new PipelinePrincipal("u-old", "Old", null, ["member"], [], clock.GetUtcNow().AddHours(1)));
      var newToken = rotatedAuth.IssueToken(new PipelinePrincipal("u-new", "New", null, ["member"], [], clock.GetUtcNow().AddHours(1)));

      await Assert.That(rotatedAuth.TryAuthenticate(oldToken, out var p1)).IsTrue();
      await Assert.That(p1!.UserId).IsEqualTo("u-old");
      await Assert.That(rotatedAuth.TryAuthenticate(newToken, out var p2)).IsTrue();
      await Assert.That(p2!.UserId).IsEqualTo("u-new");
      await Assert.That(oldAuth.TryAuthenticate(newToken, out _)).IsFalse();
   }

   [Test]
   public async Task RevokedTokenIsRejectedImmediatelyDespiteCache()
   {
      var clock = new ManualTimeProvider();
      var revocations = new InMemoryTokenRevocationStore(clock);

      using var auth = new HmacSessionAuthenticator(
         new HmacAuthOptions { SecretKey = "primary-signing-secret-32-bytes!!", EnableVerifiedTokenCache = true },
         clock,
         revocations);

      var exp = clock.GetUtcNow().AddHours(1);
      var token = auth.IssueToken(new PipelinePrincipal("u1", "A", null, [], [], exp, "jti-revoke-1"));

      await Assert.That(auth.TryAuthenticate(token, out _)).IsTrue();

      revocations.Revoke("jti-revoke-1", exp);

      await Assert.That(revocations.IsRevoked("jti-revoke-1")).IsTrue();
      await Assert.That(auth.TryAuthenticate(token, out _)).IsFalse();

      clock.Advance(TimeSpan.FromHours(2));

      await Assert.That(revocations.IsRevoked("jti-revoke-1")).IsFalse();
   }

   [Test]
   public async Task VerifiedTokenCacheRespectsUpperBoundAndRejectsDisposedAuthenticator()
   {
      var clock = new ManualTimeProvider();
      var auth = new HmacSessionAuthenticator(
         new HmacAuthOptions
         {
            SecretKey = "primary-signing-secret-32-bytes!!",
            EnableVerifiedTokenCache = true,
            MaxCachedTokens = 4
         },
         clock);

      var tokens = new string[300];

      for (var i = 0; i < tokens.Length; i++)
      {
         tokens[i] = auth.IssueToken(new PipelinePrincipal(
            string.Create(CultureInfo.InvariantCulture, $"u-{i}"),
            "User",
            null,
            [],
            [],
            clock.GetUtcNow().AddHours(1)));

         await Assert.That(auth.TryAuthenticate(tokens[i], out _)).IsTrue();
      }

      await Assert.That(auth.TryAuthenticate(tokens[0], out var firstReverified)).IsTrue();
      await Assert.That(firstReverified!.UserId).IsEqualTo("u-0");
      await Assert.That(auth.TryAuthenticate(tokens[299], out var lastReverified)).IsTrue();
      await Assert.That(lastReverified!.UserId).IsEqualTo("u-299");

      auth.Dispose();

      await Assert.That(auth.TryAuthenticate(tokens[0], out _)).IsFalse();
   }

   [Test]
   public async Task RejectAllAuthenticatorFailsClosed()
   {
      var principal = new PipelinePrincipal("u1", "A", null, [], [], DateTimeOffset.UtcNow.AddHours(1));

      await Assert.That(RejectAllTokenAuthenticator.Shared.TryAuthenticate("any-token", out _)).IsFalse();
      await Assert.That(() => RejectAllTokenAuthenticator.Shared.IssueToken(principal)).Throws<InvalidOperationException>();
   }
}
