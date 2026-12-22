# Authentication & Security

`Beskar.Pipelines` provides built-in, transport-agnostic authentication without requiring ASP.NET Core auth middleware.

## HMAC-SHA256 `v2` Session & Bearer Tokens

`HmacSessionAuthenticator` issues compact, self-contained `v2` tokens (with explicit version tag, optional `iss`/`aud` domain separation, and `iat` claim) signed with HMAC-SHA256 (`CryptographicOperations.FixedTimeEquals`) using keys of at least 32 bytes (`SecretKey` or raw `SecretKeyBytes`). `UseHmacAuthentication` extracts key bytes into a private wait-free key ring, strips secret material from the DI singleton `HmacAuthOptions`, and zeroes all key buffers on `Dispose`:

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

* **Token extraction order**: `AuthorizationHeaderName` (`Authorization: Bearer <token>`) metadata first, then `ICookieTransport` (`CookieName`), then `FallbackTokenMetadataKey` (`X-Session-Token`).
* **Lock-striped verified-token cache**: 16-shard span-keyed cache (`132 ns / 0 B` vs `526 ns` cold HMAC-SHA256). Always re-checks expiration and `ITokenRevocationStore.IsRevoked(tokenId)` on every hit; both custom `ITokenAuthenticator` results and pre-populated `PipelineContext.Principal` instances are checked for expiry and revocation during authorization.
* **Key rotation & domain separation**: Newly issued tokens use the primary key; verification evaluates all configured keys without early-return timing leakage. Configure `Issuer`, `Audience`, and optional `MinIssuedAtUtc` for cross-service isolation and emergency bulk invalidation.

## `HmacAuthOptions` Reference

| Property | Type | Default | Purpose |
| :--- | :--- | :--- | :--- |
| `SecretKey` | `string` | `""` | Primary UTF-8 signing secret (>= 32 UTF-8 bytes when `SecretKeyBytes` is empty). |
| `SecretKeyBytes` | `ReadOnlyMemory<byte>` | `default` | Preferred raw-byte primary signing secret (>= 32 bytes), avoiding immutable managed string retention. |
| `PreviousSecretKeys` | `string[]` | `[]` | Previous UTF-8 secrets (>= 32 bytes each) accepted during verification for key rotation. |
| `PreviousSecretKeyBytes` | `ReadOnlyMemory<byte>[]` | `[]` | Raw-byte previous secrets (>= 32 bytes each) accepted during verification. |
| `Issuer` | `string?` | `null` | Optional `iss` claim enforced on all verified `v2` tokens for domain separation. |
| `Audience` | `string?` | `null` | Optional `aud` claim enforced on all verified `v2` tokens for domain separation. |
| `MinIssuedAtUtc` | `DateTimeOffset?` | `null` | Rejects tokens whose `iat` timestamp precedes this cutoff (bulk invalidation). |
| `CookieName` | `string` | `"beskar_sid"` | Session cookie name when `ICookieTransport` is available. |
| `AuthorizationHeaderName` | `string` | `"Authorization"` | Header/metadata key inspected for `Bearer <token>`. |
| `FallbackTokenMetadataKey` | `string` | `"X-Session-Token"` | Response/request metadata key used on non-cookie transports (WebSockets, CLI). |
| `TokenLifetime` | `TimeSpan` | `12 hours` | Default cookie/session lifetime used by `WriteSessionToken`. |
| `EnableVerifiedTokenCache` | `bool` | `true` | Enables bounded sharded verified-token span cache. |
| `MaxCachedTokens` | `int` | `10_000` | Maximum cached tokens across 16 shards. |
| `EnforceCookieCsrfProtection` | `bool` | `true` | Validates `Sec-Fetch-Site` and `Origin` on unsafe HTTP methods authenticated via cookies. |
| `RequireBrowserOriginHeadersForCookieWrites` | `bool` | `false` | When `true`, rejects cookie-authenticated unsafe HTTP writes that omit both `Sec-Fetch-Site` and `Origin`. |
| `AllowedCookieOrigins` | `string[]` | `[]` | Explicit cross-origin allowlist (for example `"https://app.example.com"`) permitted on cookie-authenticated unsafe writes. |

## Transport-Agnostic Login & Logout (`PipelineSessionExtensions`)

Use `PipelineSessionExtensions` inside login and logout handlers so the same code writes `HttpOnly` cookies on HTTP transports and falls back to `FallbackTokenMetadataKey` on WebSockets or CLI transports:

```csharp
// Login handler:
var token = authenticator.IssueToken(principal);
context.WriteSessionToken(token, authOptions, secureCookie: true);

// Logout handler (clears cookie/metadata, resets context.Principal to Anonymous, and revokes server-side):
context.ClearSessionToken(authOptions, revocationStore, secureCookie: true);
```

## Authorization, Streams & Multi-Tenant Isolation

```csharp
[Authorize(Roles = ["member", "admin"], Scopes = ["orders:write"])]
public sealed record CreateOrderCommand(string Sku, int Quantity)
   : ICommand<PipelineResult<OrderReceipt>>;
```

* `[AllowAnonymous]` omits `AuthorizationStage` at compile time (`HonorAllowAnonymous = true`).
* `PipelinePrincipal.PartitionKey` pre-computes a length-prefixed canonical key (`"t:{len}:{TenantId}|u:{len}:{UserId}"`, or `"u:{len}:{UserId}"` when single-tenant) so rate limits, idempotency keys, and response caches isolate tenants and principals without delimiter collisions.
* `PipelineAuthorizationException` is thrown when an `[Authorize]`-decorated `IStreamQuery<T>` fails authentication or role/scope checks outside an ASP.NET Core endpoint (which automatically catches and writes a `401`/`403` JSON `PipelineErrorResponse`).

## Immediate Token Revocation

Call `ITokenRevocationStore.Revoke(principal.TokenId, principal.ExpiresAtUtc)` (or `context.ClearSessionToken(...)`) on logout or compromise. The default `InMemoryTokenRevocationStore` is bounded via `PipelineOptions.MaxRevokedTokens` (default `100_000`) with monotonic TTL preservation and zero-allocation local lookups; attach `Beskar.Pipelines.Mqtt`'s `MqttTokenRevocationSync` to broadcast revocations across cluster nodes via retained MQTT v5.0 topics.

## Fail-Closed Defaults

* Without `UseHmacAuthentication(...)` or a custom `UseAuthenticator<T>()`, `RejectAllTokenAuthenticator` rejects all tokens by default.
* `CorrelationStage` validates `X-Correlation-Id` against printable non-space ASCII (`0x21`-`0x7E`, max 128 chars, trimming only ASCII space) and replaces any invalid or control/CRLF value with a fresh 16-char hex ID.
* `ExceptionHandlingStage` shields internal exception details from client payloads and forwards raw exceptions only to `IPipelineExceptionObserver`.

## Production Security Checklist

* Load a cryptographically random >= 32-byte key from a secret vault or KMS into `SecretKeyBytes` (and rotate via `PreviousSecretKeyBytes`).
* Set `Issuer` and `Audience` per service/environment to prevent cross-service token replay.
* Serve over HTTPS with `secureCookie: true` (`CookieSpec.SecureSession`) and keep `EnforceCookieCsrfProtection = true`.
* Keep `[CacheResponse]` `VaryByPrincipal = true` on authenticated user-specific queries (automatic default when `[Authorize]` is present).
* Never return raw session tokens in JSON response bodies when relying on `HttpOnly` browser cookies.
