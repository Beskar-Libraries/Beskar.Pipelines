using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Beskar.Memory.Owners;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Auth;

/// <summary>
/// Reflection-free, single-pass constant-time HMAC-SHA256 token issuer and authenticator supporting key rotation and server-side revocation.
/// </summary>
public sealed class HmacSessionAuthenticator : ITokenAuthenticator, IDisposable
{
   private const int MacLength = 32;
   private const int MaxPayloadUtf8Bytes = 4096;
   private const long MinUnixSeconds = -62135596800L;
   private const long MaxUnixSeconds = 253402300799L;
   private const string TokenVersionV2 = "v2";

   private static readonly int MaxTokenCharLength =
      Base64Url.GetEncodedLength(MaxPayloadUtf8Bytes) + 1 + Base64Url.GetEncodedLength(MacLength);

   private readonly byte[] _primaryKey;
   private readonly byte[][] _verificationKeys;
   private readonly TimeProvider _timeProvider;
   private readonly ITokenRevocationStore? _revocationStore;
   private readonly VerifiedTokenCache? _tokenCache;

   private readonly string _expectedIssuer;
   private readonly string _escapedIssuer;
   private readonly string _expectedAudience;
   private readonly string _escapedAudience;
   private readonly DateTimeOffset? _minIssuedAtUtc;

   private int _keyState;
   private int _disposed;

   /// <summary>Initializes a new <see cref="HmacSessionAuthenticator"/> with primary and optional rotated verification keys.</summary>
   public HmacSessionAuthenticator(
      HmacAuthOptions options,
      TimeProvider? timeProvider = null,
      ITokenRevocationStore? revocationStore = null)
      : this(options, HmacKeyMaterial.ExtractAndValidate(options), cloneKeyMaterial: false, timeProvider, revocationStore)
   {
   }

   internal HmacSessionAuthenticator(
      HmacAuthOptions options,
      HmacKeyMaterial keyMaterial,
      bool cloneKeyMaterial,
      TimeProvider? timeProvider = null,
      ITokenRevocationStore? revocationStore = null)
   {
      ArgumentNullException.ThrowIfNull(options);
      ArgumentNullException.ThrowIfNull(keyMaterial);

      if (cloneKeyMaterial)
      {
         keyMaterial.CloneKeys(out _primaryKey, out _verificationKeys);
      }
      else
      {
         keyMaterial.TakeKeys(out _primaryKey, out _verificationKeys);
      }

      _timeProvider = timeProvider ?? TimeProvider.System;
      _revocationStore = revocationStore;
      _tokenCache = options.EnableVerifiedTokenCache
         ? new VerifiedTokenCache(options.MaxCachedTokens)
         : null;
      _expectedIssuer = string.IsNullOrWhiteSpace(options.Issuer) ? string.Empty : options.Issuer.Trim();
      _escapedIssuer = EscapeField(_expectedIssuer);
      _expectedAudience = string.IsNullOrWhiteSpace(options.Audience) ? string.Empty : options.Audience.Trim();
      _escapedAudience = EscapeField(_expectedAudience);
      _minIssuedAtUtc = options.MinIssuedAtUtc;
   }

   /// <inheritdoc />
   public string IssueToken(PipelinePrincipal principal)
   {
      ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
      ArgumentNullException.ThrowIfNull(principal);

      if (string.IsNullOrWhiteSpace(principal.UserId))
      {
         throw new ArgumentException("Cannot issue a token for an anonymous principal or blank UserId.", nameof(principal));
      }

      var issuedAtUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
      var expiresUnix = principal.ExpiresAtUtc.ToUnixTimeSeconds();
      var rolesCsv = JoinEscapedCsv(principal.Roles.Span);
      var scopesCsv = JoinEscapedCsv(principal.Scopes.Span);
      var tokenId = string.IsNullOrWhiteSpace(principal.TokenId)
         ? Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)
         : principal.TokenId;

      var payloadText = string.Create(
         CultureInfo.InvariantCulture,
         $"{TokenVersionV2}|{_escapedIssuer}|{_escapedAudience}|{issuedAtUnix}|{EscapeField(principal.UserId)}|{EscapeField(principal.DisplayName)}|{EscapeField(principal.TenantId ?? string.Empty)}|{rolesCsv}|{scopesCsv}|{expiresUnix}|{EscapeField(tokenId)}");

      var payloadByteCount = Encoding.UTF8.GetByteCount(payloadText);

      if (payloadByteCount > MaxPayloadUtf8Bytes)
      {
         throw new ArgumentException(
            string.Create(
               CultureInfo.InvariantCulture,
               $"Encoded principal payload ({payloadByteCount} bytes) exceeds maximum token size of {MaxPayloadUtf8Bytes} bytes."),
            nameof(principal));
      }

      using var payloadOwner = SpanOwner<byte>.Allocate(payloadByteCount);
      var payloadSpan = payloadOwner.Span;
      Span<byte> mac = stackalloc byte[MacLength];

      try
      {
         Encoding.UTF8.GetBytes(payloadText, payloadSpan);

         if (!TryAcquireKeyRead())
         {
            throw new ObjectDisposedException(nameof(HmacSessionAuthenticator));
         }

         try
         {
            HMACSHA256.HashData(_primaryKey, payloadSpan, mac);
         }
         finally
         {
            ReleaseKeyRead();
         }

         var encodedPayloadLen = Base64Url.GetEncodedLength(payloadByteCount);
         var encodedMacLen = Base64Url.GetEncodedLength(MacLength);
         var totalChars = encodedPayloadLen + 1 + encodedMacLen;

         using var charOwner = SpanOwner<char>.Allocate(totalChars);
         var dest = charOwner.Span;

         try
         {
            var writtenPayload = Base64Url.EncodeToChars(payloadSpan, dest);
            dest[writtenPayload] = '.';
            var writtenMac = Base64Url.EncodeToChars(mac, dest[(writtenPayload + 1)..]);

            return new string(dest[..(writtenPayload + 1 + writtenMac)]);
         }
         finally
         {
            dest.Clear();
         }
      }
      finally
      {
         CryptographicOperations.ZeroMemory(mac);
         CryptographicOperations.ZeroMemory(payloadSpan);
      }
   }

   /// <inheritdoc />
   public bool TryAuthenticate(ReadOnlySpan<char> token, [NotNullWhen(true)] out PipelinePrincipal? principal)
   {
      principal = null;

      if (Volatile.Read(ref _disposed) != 0)
      {
         return false;
      }

      token = token.Trim();

      if (token.IsEmpty || token.Length > MaxTokenCharLength)
      {
         return false;
      }

      if (_tokenCache is not null && _tokenCache.TryGet(token, out var cached))
      {
         if (cached.ExpiresAtUtc <= _timeProvider.GetUtcNow()
            || (_revocationStore is not null && !string.IsNullOrEmpty(cached.TokenId) && _revocationStore.IsRevoked(cached.TokenId)))
         {
            _tokenCache.Remove(token);
            return false;
         }

         principal = cached;
         return true;
      }

      var dotIndex = token.IndexOf('.');

      if (dotIndex <= 0 || dotIndex >= token.Length - 1)
      {
         return false;
      }

      var payloadChars = token[..dotIndex];
      var macChars = token[(dotIndex + 1)..];

      if (macChars.IndexOf('.') >= 0)
      {
         return false;
      }

      var maxMacBytes = Base64Url.GetMaxDecodedLength(macChars.Length);

      if (maxMacBytes is < MacLength or > 64)
      {
         return false;
      }

      Span<byte> decodedMacBuf = stackalloc byte[64];

      try
      {
         if (Base64Url.DecodeFromChars(macChars, decodedMacBuf, out _, out var macWritten) != OperationStatus.Done
            || macWritten != MacLength)
         {
            return false;
         }

         var maxPayloadBytes = Base64Url.GetMaxDecodedLength(payloadChars.Length);

         if (maxPayloadBytes is <= 0 or > MaxPayloadUtf8Bytes)
         {
            return false;
         }

         using var payloadOwner = SpanOwner<byte>.Allocate(maxPayloadBytes);
         var payloadBuf = payloadOwner.Span;

         try
         {
            if (Base64Url.DecodeFromChars(payloadChars, payloadBuf, out _, out var payloadLen) != OperationStatus.Done
               || payloadLen <= 0)
            {
               return false;
            }

            var payloadBytes = payloadBuf[..payloadLen];

            if (!VerifySignatureConstantTime(payloadBytes, decodedMacBuf[..MacLength]))
            {
               return false;
            }

            var maxChars = Encoding.UTF8.GetMaxCharCount(payloadLen);
            using var textOwner = SpanOwner<char>.Allocate(maxChars);
            var textBuf = textOwner.Span;

            try
            {
               var charLen = Encoding.UTF8.GetChars(payloadBytes, textBuf);

               if (!TryParsePayload(textBuf[..charLen], out var parsedPrincipal))
               {
                  return false;
               }

               if (Volatile.Read(ref _disposed) != 0)
               {
                  return false;
               }

               principal = parsedPrincipal;
               _tokenCache?.Set(token, principal, _timeProvider.GetUtcNow());

               if (Volatile.Read(ref _disposed) != 0)
               {
                  _tokenCache?.Remove(token);
                  principal = null;
                  return false;
               }

               return true;
            }
            finally
            {
               textBuf.Clear();
            }
         }
         finally
         {
            CryptographicOperations.ZeroMemory(payloadBuf);
         }
      }
      finally
      {
         CryptographicOperations.ZeroMemory(decodedMacBuf);
      }
   }

   private bool TryParsePayload(ReadOnlySpan<char> remaining, [NotNullWhen(true)] out PipelinePrincipal? principal)
   {
      principal = null;

      if (!TryReadSegment(ref remaining, out var versionSpan)
         || !versionSpan.SequenceEqual(TokenVersionV2.AsSpan())
         || !TryReadSegment(ref remaining, out var issSpan)
         || !TryReadSegment(ref remaining, out var audSpan)
         || !TryReadSegment(ref remaining, out var iatSpan)
         || !TryReadSegment(ref remaining, out var userSpan)
         || !TryReadSegment(ref remaining, out var nameSpan)
         || !TryReadSegment(ref remaining, out var tenantSpan)
         || !TryReadSegment(ref remaining, out var rolesSpan)
         || !TryReadSegment(ref remaining, out var scopesSpan)
         || !TryReadSegment(ref remaining, out var expSpan)
         || remaining.IndexOf('|') >= 0)
      {
         return false;
      }

      if (!string.Equals(UnescapeSpan(issSpan), _expectedIssuer, StringComparison.Ordinal)
         || !string.Equals(UnescapeSpan(audSpan), _expectedAudience, StringComparison.Ordinal))
      {
         return false;
      }

      if (!long.TryParse(iatSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iatUnix)
         || iatUnix < MinUnixSeconds
         || iatUnix > MaxUnixSeconds)
      {
         return false;
      }

      if (_minIssuedAtUtc is { } minIat && DateTimeOffset.FromUnixTimeSeconds(iatUnix) < minIat)
      {
         return false;
      }

      var tokenIdSpan = remaining;

      if (!long.TryParse(expSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expUnix)
         || expUnix < MinUnixSeconds
         || expUnix > MaxUnixSeconds)
      {
         return false;
      }

      var expiresAt = DateTimeOffset.FromUnixTimeSeconds(expUnix);

      if (expiresAt <= _timeProvider.GetUtcNow())
      {
         return false;
      }

      var tokenId = UnescapeSpan(tokenIdSpan);

      if (string.IsNullOrWhiteSpace(tokenId))
      {
         return false;
      }

      if (_revocationStore is not null && _revocationStore.IsRevoked(tokenId))
      {
         return false;
      }

      var userId = UnescapeSpan(userSpan);

      if (string.IsNullOrWhiteSpace(userId))
      {
         return false;
      }

      var displayName = UnescapeSpan(nameSpan);
      var tenantId = tenantSpan.IsEmpty ? null : UnescapeSpan(tenantSpan);
      var roles = SplitEscapedCsv(rolesSpan);
      var scopes = SplitEscapedCsv(scopesSpan);

      principal = new PipelinePrincipal(userId, displayName, tenantId, roles, scopes, expiresAt, tokenId);
      return true;
   }

   /// <summary>Zeroes retained signing key buffers and clears cached tokens on disposal.</summary>
   public void Dispose()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      while (true)
      {
         var state = Volatile.Read(ref _keyState);

         if (state < 0)
         {
            break;
         }

         if (Interlocked.CompareExchange(ref _keyState, state | int.MinValue, state) == state)
         {
            break;
         }
      }

      var spin = new SpinWait();

      while ((Volatile.Read(ref _keyState) & int.MaxValue) != 0)
      {
         spin.SpinOnce();
      }

      for (var i = 0; i < _verificationKeys.Length; i++)
      {
         CryptographicOperations.ZeroMemory(_verificationKeys[i]);
      }

      _tokenCache?.Clear();
   }

   private bool TryAcquireKeyRead()
   {
      while (true)
      {
         var state = Volatile.Read(ref _keyState);

         if (state < 0 || state == int.MaxValue)
         {
            return false;
         }

         if (Interlocked.CompareExchange(ref _keyState, state + 1, state) == state)
         {
            return true;
         }
      }
   }

   private void ReleaseKeyRead()
      => Interlocked.Decrement(ref _keyState);

   private bool VerifySignatureConstantTime(ReadOnlySpan<byte> payloadBytes, ReadOnlySpan<byte> candidateMac)
   {
      if (!TryAcquireKeyRead())
      {
         return false;
      }

      Span<byte> expectedMac = stackalloc byte[MacLength];

      try
      {
         var matched = 0;

         for (var i = 0; i < _verificationKeys.Length; i++)
         {
            HMACSHA256.HashData(_verificationKeys[i], payloadBytes, expectedMac);
            matched |= CryptographicOperations.FixedTimeEquals(candidateMac, expectedMac) ? 1 : 0;
         }

         return matched != 0;
      }
      finally
      {
         ReleaseKeyRead();
         CryptographicOperations.ZeroMemory(expectedMac);
      }
   }

   private static bool TryReadSegment(scoped ref ReadOnlySpan<char> source, out ReadOnlySpan<char> segment)
   {
      var idx = source.IndexOf('|');

      if (idx < 0)
      {
         segment = default;
         return false;
      }

      segment = source[..idx];
      source = source[(idx + 1)..];
      return true;
   }

   private static string JoinEscapedCsv(ReadOnlySpan<string> items)
   {
      if (items.IsEmpty)
      {
         return string.Empty;
      }

      if (items.Length == 1)
      {
         return EscapeCsvItem(items[0]);
      }

      var sb = new StringBuilder(items.Length * 12);

      for (var i = 0; i < items.Length; i++)
      {
         if (i > 0)
         {
            sb.Append(',');
         }

         sb.Append(EscapeCsvItem(items[i]));
      }

      return sb.ToString();
   }

   private static string[] SplitEscapedCsv(ReadOnlySpan<char> raw)
   {
      if (raw.IsEmpty)
      {
         return [];
      }

      var count = 1;

      for (var i = 0; i < raw.Length; i++)
      {
         if (raw[i] == ',')
         {
            count++;
         }
      }

      var result = new string[count];
      var filled = 0;

      while (!raw.IsEmpty)
      {
         var comma = raw.IndexOf(',');
         ReadOnlySpan<char> part;

         if (comma >= 0)
         {
            part = raw[..comma].Trim();
            raw = raw[(comma + 1)..];
         }
         else
         {
            part = raw.Trim();
            raw = default;
         }

         if (!part.IsEmpty)
         {
            result[filled++] = UnescapeCsvItem(part);
         }
      }

      return filled == result.Length ? result : result[..filled];
   }

   private static string EscapeField(string? value)
   {
      if (string.IsNullOrEmpty(value))
      {
         return string.Empty;
      }

      if (value.IndexOf('%') < 0 && value.IndexOf('|') < 0)
      {
         return value;
      }

      return value.Replace("%", "%25", StringComparison.Ordinal).Replace("|", "%7C", StringComparison.Ordinal);
   }

   private static string EscapeCsvItem(string? value)
   {
      if (string.IsNullOrEmpty(value))
      {
         return string.Empty;
      }

      if (value.IndexOf('%') < 0 && value.IndexOf('|') < 0 && value.IndexOf(',') < 0)
      {
         return value;
      }

      return value
         .Replace("%", "%25", StringComparison.Ordinal)
         .Replace("|", "%7C", StringComparison.Ordinal)
         .Replace(",", "%2C", StringComparison.Ordinal);
   }

   private static string UnescapeSpan(ReadOnlySpan<char> span)
   {
      if (span.IsEmpty)
      {
         return string.Empty;
      }

      var s = new string(span);

      if (span.IndexOf('%') < 0)
      {
         return s;
      }

      return s.Replace("%7C", "|", StringComparison.Ordinal).Replace("%25", "%", StringComparison.Ordinal);
   }

   private static string UnescapeCsvItem(ReadOnlySpan<char> span)
   {
      if (span.IsEmpty)
      {
         return string.Empty;
      }

      var s = new string(span);

      if (span.IndexOf('%') < 0)
      {
         return s;
      }

      return s
         .Replace("%2C", ",", StringComparison.Ordinal)
         .Replace("%7C", "|", StringComparison.Ordinal)
         .Replace("%25", "%", StringComparison.Ordinal);
   }
}
