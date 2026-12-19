# Authentication & Security

`Beskar.Pipelines` provides built-in, transport-agnostic authentication without requiring ASP.NET Core auth middleware.

## HMAC-SHA256 Session & Bearer Tokens

`HmacSessionAuthenticator` issues compact, self-contained `v2` tokens (with version tag, optional `iss`/`aud` domain separation, and `iat` claim) signed with HMAC-SHA256 (`CryptographicOperations.FixedTimeEquals`) using keys of at least 32 bytes (`SecretKey` or raw `SecretKeyBytes`), never retaining secret material in the DI singleton `HmacAuthOptions`, and zeroizing signing key buffers on `Dispose`:

```csharp
services
   .AddBeskarPipelines()
   .UseHmacAuthentication(auth =>
   {
      auth.SecretKeyBytes = currentSigningKeyBytes; // or SecretKey (>= 32 bytes)
      auth.PreviousSecretKeyBytes = [previousSigningKeyBytes]; // zero-downtime key rotation
      auth.Issuer = "orders-api";
      auth.Audience = "web";
      auth.CookieName = "beskar_sid";
      auth.TokenLifetime = TimeSpan.FromHours(12);
      auth.EnableVerifiedTokenCache = true;
      auth.MaxCachedTokens = 10_000;
   });
```

* **Token extraction order**: `Authorization: Bearer <token>` metadata first, then `ICookieTransport` (`CookieName`), then `FallbackTokenMetadataKey` (`X-Session-Token`).
* **Verified-token cache**: Bounded span-keyed cache (`132 ns / 0 B` vs `526 ns` cold HMAC-SHA256). Always re-checks expiration and `ITokenRevocationStore.IsRevoked(tokenId)` on every hit, and pre-populated `PipelineContext.Principal` instances are also re-checked for expiry and revocation during authorization.
* **Key rotation & domain separation**: Newly issued tokens use the primary key; verification evaluates all configured keys without early-return timing leakage. Configure `Issuer`, `Audience`, and optional `MinIssuedAtUtc` for cross-service isolation and emergency bulk invalidation.

## Authorization & Multi-Tenant Isolation

```csharp
[Authorize(Roles = ["member", "admin"], Scopes = ["orders:write"])]
public sealed record CreateOrderCommand(string Sku, int Quantity)
   : ICommand<PipelineResult<OrderReceipt>>;
```

* `[AllowAnonymous]` omits `AuthorizationStage` at compile time (`HonorAllowAnonymous = true`).
* `PipelinePrincipal.PartitionKey` pre-computes a length-prefixed canonical key (`"t:{len}:{TenantId}|u:{len}:{UserId}"`, or `"u:{len}:{UserId}"` when single-tenant) so rate limits, idempotency keys, and response caches isolate tenants and principals without delimiter collisions or per-request string allocations.

## Immediate Token Revocation

Call `ITokenRevocationStore.Revoke(principal.TokenId, principal.ExpiresAtUtc)` on logout or compromise. The default `InMemoryTokenRevocationStore` tracks revoked IDs until expiration (`~1.2 ns / 0 B` lookup); attach `Beskar.Pipelines.Mqtt`'s `MqttTokenRevocationSync` to broadcast revocations across cluster nodes via retained MQTT v5.0 topics.

## Fail-Closed Defaults

* Without `UseHmacAuthentication(...)` or a custom `UseAuthenticator<T>()`, `RejectAllTokenAuthenticator` rejects all tokens by default.
* `CorrelationStage` strips CR/LF/control characters and clamps length to prevent HTTP header injection.
* `ExceptionHandlingStage` shields internal exception details from client payloads and forwards raw exceptions only to `IPipelineExceptionObserver`.
