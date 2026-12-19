using System.Globalization;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Enums;
using Beskar.Pipelines.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Beskar.Pipelines.Tests.Suites;

public sealed class ContractsModelsAndAttributesTests
{
   [Test]
   [Arguments(PipelineErrorKind.Validation, "Validation")]
   [Arguments(PipelineErrorKind.Unauthorized, "Unauthorized")]
   [Arguments(PipelineErrorKind.Forbidden, "Forbidden")]
   [Arguments(PipelineErrorKind.NotFound, "NotFound")]
   [Arguments(PipelineErrorKind.Conflict, "Conflict")]
   [Arguments(PipelineErrorKind.RateLimited, "RateLimited")]
   [Arguments(PipelineErrorKind.Unavailable, "Unavailable")]
   [Arguments(PipelineErrorKind.Unexpected, "Unexpected")]
   public async Task PipelineErrorKindFastStringMatchesEnumName(PipelineErrorKind kind, string expected)
   {
      await Assert.That(kind.ToFastString()).IsEqualTo(expected);
   }

   [Test]
   [Arguments("Validation", PipelineErrorKind.Validation, null)]
   [Arguments("Unauthorized", PipelineErrorKind.Unauthorized, null)]
   [Arguments("Forbidden", PipelineErrorKind.Forbidden, null)]
   [Arguments("NotFound", PipelineErrorKind.NotFound, null)]
   [Arguments("Conflict", PipelineErrorKind.Conflict, null)]
   [Arguments("RateLimited", PipelineErrorKind.RateLimited, 30)]
   [Arguments("Unavailable", PipelineErrorKind.Unavailable, 15)]
   [Arguments("UnavailableNoRetry", PipelineErrorKind.Unavailable, null)]
   [Arguments("Unexpected", PipelineErrorKind.Unexpected, null)]
   public async Task PipelineErrorFactoriesPopulateKindCodeMessageAndRetryAfter(
      string factoryName,
      PipelineErrorKind expectedKind,
      int? expectedRetry)
   {
      var error = factoryName switch
      {
         "Validation" => PipelineError.Validation("c.val", "m.val"),
         "Unauthorized" => PipelineError.Unauthorized("c.unauth", "m.unauth"),
         "Forbidden" => PipelineError.Forbidden("c.forb", "m.forb"),
         "NotFound" => PipelineError.NotFound("c.nf", "m.nf"),
         "Conflict" => PipelineError.Conflict("c.conf", "m.conf"),
         "RateLimited" => PipelineError.RateLimited("c.rl", "m.rl", 30),
         "Unavailable" => PipelineError.Unavailable("c.unavail", "m.unavail", 15),
         "UnavailableNoRetry" => PipelineError.Unavailable("c.unavail", "m.unavail"),
         _ => PipelineError.Unexpected("c.err", "m.err")
      };

      await Assert.That(error.Kind).IsEqualTo(expectedKind);
      await Assert.That(error.RetryAfterSeconds).IsEqualTo(expectedRetry);
      await Assert.That(error.Code.Length).IsGreaterThan(0);
      await Assert.That(error.Message.Length).IsGreaterThan(0);
   }

   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(-42)]
   [Arguments(int.MaxValue)]
   [Arguments(int.MinValue)]
   public async Task PipelineResultSuccessCoversTryGetImplicitAndMemoryConversion(int input)
   {
      PipelineResult<int> implicitOk = input;
      var explicitOk = PipelineResult<int>.Ok(input);

      await Assert.That(implicitOk.IsSuccess).IsTrue();
      await Assert.That(implicitOk.IsFailure).IsFalse();
      await Assert.That(implicitOk.Value).IsEqualTo(input);
      await Assert.That(implicitOk).IsEqualTo(explicitOk);
      await Assert.That(implicitOk.TryGetValue(out var val) && val == input).IsTrue();
      await Assert.That(implicitOk.TryGetError(out _)).IsFalse();
      await Assert.That(() => implicitOk.Error).Throws<InvalidOperationException>();

      var mem = implicitOk.ToMemoryResult();
      await Assert.That(mem.Failed).IsFalse();
      await Assert.That(mem.Success).IsEqualTo(input);
   }

   [Test]
   [Arguments(PipelineErrorKind.Validation)]
   [Arguments(PipelineErrorKind.Unauthorized)]
   [Arguments(PipelineErrorKind.Forbidden)]
   [Arguments(PipelineErrorKind.NotFound)]
   [Arguments(PipelineErrorKind.Conflict)]
   [Arguments(PipelineErrorKind.RateLimited)]
   [Arguments(PipelineErrorKind.Unavailable)]
   [Arguments(PipelineErrorKind.Unexpected)]
   public async Task PipelineResultFailureCoversFromErrorImplicitAndMemoryConversion(PipelineErrorKind kind)
   {
      var err = new PipelineError(kind, "err.code", "err.msg", kind == PipelineErrorKind.RateLimited ? 10 : null);
      PipelineResult<string> implicitFail = err;
      var fromErr = PipelineResult<string>.FromError(in err);
      var explicitFail = PipelineResult<string>.Fail(in err);

      await Assert.That(implicitFail.IsFailure).IsTrue();
      await Assert.That(implicitFail.IsSuccess).IsFalse();
      await Assert.That(implicitFail.Error).IsEqualTo(err);
      await Assert.That(implicitFail).IsEqualTo(fromErr);
      await Assert.That(implicitFail).IsEqualTo(explicitFail);
      await Assert.That(implicitFail.TryGetValue(out _)).IsFalse();
      await Assert.That(implicitFail.TryGetError(out var extracted) && extracted == err).IsTrue();
      await Assert.That(() => implicitFail.Value).Throws<InvalidOperationException>();

      var mem = implicitFail.ToMemoryResult();
      await Assert.That(mem.Failed).IsTrue();
      await Assert.That(mem.Error).IsEqualTo(err);
   }

   [Test]
   [MatrixDataSource]
   public async Task CookieSpecPresetsAndCustomCombinationsPreserveFlags(
      [Matrix(true, false)] bool secure,
      [Matrix(CookieSameSite.Unspecified, CookieSameSite.None, CookieSameSite.Lax, CookieSameSite.Strict)] CookieSameSite sameSite)
   {
      var session = CookieSpec.SecureSession(TimeSpan.FromMinutes(30), secure);
      var pref = CookieSpec.Preference(TimeSpan.FromDays(7), secure);
      var custom = new CookieSpec(TimeSpan.FromSeconds(45), "/api", "example.com", HttpOnly: false, Secure: secure, SameSite: sameSite);

      await Assert.That(session.HttpOnly).IsTrue();
      await Assert.That(session.Secure).IsEqualTo(secure);
      await Assert.That(session.SameSite).IsEqualTo(CookieSameSite.Lax);
      await Assert.That(pref.HttpOnly).IsFalse();
      await Assert.That(pref.Secure).IsEqualTo(secure);
      await Assert.That(custom.Path).IsEqualTo("/api");
      await Assert.That(custom.Domain).IsEqualTo("example.com");
      await Assert.That(custom.SameSite).IsEqualTo(sameSite);
   }

   [Test]
   [Arguments("u1", "t1", "t:2:t1|u:2:u1")]
   [Arguments("u1", null, "u:2:u1")]
   [Arguments("u1", "", "u:2:u1")]
   [Arguments("user-42", "tenant-99", "t:9:tenant-99|u:7:user-42")]
   public async Task PipelinePrincipalPartitionKeyReflectsTenantPresence(string userId, string? tenantId, string expectedPartition)
   {
      var principal = new PipelinePrincipal(userId, "Name", tenantId, ["admin", "ops"], ["r:a", "r:b"], DateTimeOffset.UtcNow.AddHours(1), "jti-1");

      await Assert.That(principal.IsAuthenticated).IsTrue();
      await Assert.That(principal.PartitionKey).IsEqualTo(expectedPartition);
      await Assert.That(PipelinePrincipal.Anonymous.IsAuthenticated).IsFalse();
      await Assert.That(PipelinePrincipal.Anonymous.PartitionKey).IsEqualTo(string.Empty);
   }

   [Test]
   public async Task PipelinePrincipalPartitionKeyPreventsColonAndPipeCollisions()
   {
      var exp = DateTimeOffset.UtcNow.AddHours(1);
      var p1 = new PipelinePrincipal("b:c", "A", "a", [], [], exp);
      var p2 = new PipelinePrincipal("c", "B", "a:b", [], [], exp);
      var p3 = new PipelinePrincipal("a:b:c", "C", null, [], [], exp);
      var p4 = new PipelinePrincipal("t:1:a|u:3:b:c", "D", null, [], [], exp);
      var p5 = new PipelinePrincipal("anon", "E", null, [], [], exp);

      string[] keys = [p1.PartitionKey, p2.PartitionKey, p3.PartitionKey, p4.PartitionKey, p5.PartitionKey, "anon"];

      await Assert.That(keys.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(keys.Length);
   }

   [Test]
   [Arguments("admin", true)]
   [Arguments("ADMIN", true)]
   [Arguments("Ops", true)]
   [Arguments("guest", false)]
   [Arguments("", false)]
   public async Task PipelinePrincipalHasRoleMatchesCaseInsensitively(string queryRole, bool expected)
   {
      var principal = new PipelinePrincipal("u1", "Name", null, ["admin", "ops"], ["orders:read", "orders:write"], DateTimeOffset.UtcNow.AddHours(1));

      await Assert.That(principal.HasRole(queryRole)).IsEqualTo(expected);
   }

   [Test]
   [Arguments("orders:read", true)]
   [Arguments("orders:write", true)]
   [Arguments("ORDERS:READ", false)]
   [Arguments("billing:write", false)]
   public async Task PipelinePrincipalHasAllScopesIsCaseSensitive(string requiredScope, bool expected)
   {
      var principal = new PipelinePrincipal("u1", "Name", null, ["admin"], ["orders:read", "orders:write"], DateTimeOffset.UtcNow.AddHours(1));

      await Assert.That(principal.HasAllScopes([requiredScope])).IsEqualTo(expected);
   }

   [Test]
   [Arguments("bucket-a", 10, 60, true)]
   [Arguments("bucket-b", 1, 1, false)]
   [Arguments("bucket-c", 500, 3600, true)]
   public async Task RateLimitAttributeAndPolicyExposeExpectedProperties(string bucket, int permits, int windowSeconds, bool partitionByPrincipal)
   {
      var attr = new RateLimitAttribute(bucket, permits, windowSeconds) { PartitionByPrincipal = partitionByPrincipal };
      var policy = new RateLimitPolicy(bucket, permits, windowSeconds, partitionByPrincipal);

      await Assert.That(attr.Bucket).IsEqualTo(bucket);
      await Assert.That(attr.Permits).IsEqualTo(permits);
      await Assert.That(attr.WindowSeconds).IsEqualTo(windowSeconds);
      await Assert.That(attr.PartitionByPrincipal).IsEqualTo(partitionByPrincipal);
      await Assert.That(policy.PermitsText).IsEqualTo(permits.ToString(CultureInfo.InvariantCulture));
   }

   [Test]
   [Arguments(ServiceLifetime.Transient)]
   [Arguments(ServiceLifetime.Scoped)]
   [Arguments(ServiceLifetime.Singleton)]
   public async Task ContractAttributesStoreConfiguredMetadataCleanly(ServiceLifetime lifetime)
   {
      var handlerAttr = new PipelineHandlerAttribute(lifetime);
      var pipeAttr = new PipelineAttribute("admin");
      var modAttr = new PipelineModuleAttribute("Orders");
      var distAttr = new DistributedEventAttribute("orders/created");
      var timeoutAttr = new PipelineTimeoutAttribute(250);
      var retryAttr = new PipelineRetryAttribute(4, 25);
      var concAttr = new ConcurrencyLimitAttribute("bulk", 8);
      var cacheAttr = new CacheResponseAttribute(120) { VaryByLanguage = false, VaryByPrincipal = true };
      var idemAttr = new IdempotentAttribute(90) { RequireKey = false };
      var httpAttr = new HttpEndpointAttribute("POST", "/api/x")
      {
         BodyMode = HttpBodyMode.Pipe,
         ResponseMode = HttpResponseMode.Pipe,
         SuccessStatusCode = 201,
         SseEventName = "tick"
      };
      var routeAttr = new FromRouteParamAttribute("id");
      var queryAttr = new FromQueryParamAttribute("q");
      var headerAttr = new FromHeaderParamAttribute("X-H");
      var cookieAttr = new FromCookieParamAttribute("ck");
      var stageAttr = new PipelineStageAttribute(123)
      {
         RequiresAttribute = typeof(AuthorizeAttribute),
         OnlyWhenFailureFactory = true,
         HonorAllowAnonymous = true,
         Pipelines = ["a"],
         ExcludedPipelines = ["b"]
      };
      var skipAttr = new SkipPipelineStageAttribute(typeof(object));

      await Assert.That(handlerAttr.Lifetime).IsEqualTo(lifetime);
      await Assert.That(pipeAttr.Name).IsEqualTo("admin");
      await Assert.That(modAttr.Name).IsEqualTo("Orders");
      await Assert.That(distAttr.Topic).IsEqualTo("orders/created");
      await Assert.That(timeoutAttr.Milliseconds).IsEqualTo(250);
      await Assert.That(retryAttr.MaxAttempts).IsEqualTo(4);
      await Assert.That(retryAttr.BaseDelayMilliseconds).IsEqualTo(25);
      await Assert.That(concAttr.Bucket).IsEqualTo("bulk");
      await Assert.That(concAttr.MaxConcurrent).IsEqualTo(8);
      await Assert.That(cacheAttr.TtlSeconds).IsEqualTo(120);
      await Assert.That(cacheAttr.VaryByLanguage).IsFalse();
      await Assert.That(cacheAttr.VaryByPrincipal).IsTrue();
      await Assert.That(idemAttr.TtlSeconds).IsEqualTo(90);
      await Assert.That(idemAttr.RequireKey).IsFalse();
      await Assert.That(httpAttr.Method).IsEqualTo("POST");
      await Assert.That(httpAttr.Route).IsEqualTo("/api/x");
      await Assert.That(httpAttr.BodyMode).IsEqualTo(HttpBodyMode.Pipe);
      await Assert.That(httpAttr.ResponseMode).IsEqualTo(HttpResponseMode.Pipe);
      await Assert.That(httpAttr.SuccessStatusCode).IsEqualTo(201);
      await Assert.That(httpAttr.SseEventName).IsEqualTo("tick");
      await Assert.That(routeAttr.Name).IsEqualTo("id");
      await Assert.That(queryAttr.Name).IsEqualTo("q");
      await Assert.That(headerAttr.Name).IsEqualTo("X-H");
      await Assert.That(cookieAttr.Name).IsEqualTo("ck");
      await Assert.That(stageAttr.Order).IsEqualTo(123);
      await Assert.That(skipAttr.StageType).IsEqualTo(typeof(object));
      await Assert.That(PipelineUnit.Ok.IsSuccess).IsTrue();
      await Assert.That(PipelineUnit.Ok.Value).IsEqualTo(PipelineUnit.Value);
   }
}
