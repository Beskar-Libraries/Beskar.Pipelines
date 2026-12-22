using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Beskar.Pipelines.Auth;

internal sealed class HmacKeyMaterial
{
   private byte[]? _primaryKey;
   private byte[][]? _verificationKeys;

   private HmacKeyMaterial(byte[] primaryKey, byte[][] verificationKeys)
   {
      _primaryKey = primaryKey;
      _verificationKeys = verificationKeys;
   }

   public static HmacKeyMaterial ExtractAndValidate(HmacAuthOptions options)
   {
      ArgumentNullException.ThrowIfNull(options);

      var primaryKey = ExtractPrimaryKey(options);
      var prevStrings = options.PreviousSecretKeys ?? [];
      var prevBytes = options.PreviousSecretKeyBytes ?? [];
      var keys = new List<byte[]>(1 + prevStrings.Length + prevBytes.Length) { primaryKey };

      try
      {
         for (var i = 0; i < prevBytes.Length; i++)
         {
            var candidate = prevBytes[i];

            if (candidate.IsEmpty)
            {
               continue;
            }

            if (candidate.Length < HmacAuthOptions.MinimumSecretKeyBytes)
            {
               throw new ArgumentException(
                  string.Create(
                     CultureInfo.InvariantCulture,
                     $"Previous HMAC secret key bytes must be at least {HmacAuthOptions.MinimumSecretKeyBytes} bytes."),
                  nameof(options));
            }

            keys.Add(candidate.ToArray());
         }

         for (var i = 0; i < prevStrings.Length; i++)
         {
            var prev = prevStrings[i];

            if (string.IsNullOrWhiteSpace(prev))
            {
               continue;
            }

            var bytes = Encoding.UTF8.GetBytes(prev);

            if (bytes.Length < HmacAuthOptions.MinimumSecretKeyBytes)
            {
               CryptographicOperations.ZeroMemory(bytes);
               throw new ArgumentException(
                  string.Create(
                     CultureInfo.InvariantCulture,
                     $"Previous HMAC secret keys must be at least {HmacAuthOptions.MinimumSecretKeyBytes} UTF-8 bytes."),
                  nameof(options));
            }

            keys.Add(bytes);
         }

         return new HmacKeyMaterial(primaryKey, [.. keys]);
      }
      catch
      {
         for (var i = 0; i < keys.Count; i++)
         {
            CryptographicOperations.ZeroMemory(keys[i]);
         }

         throw;
      }
   }

   public void TakeKeys(out byte[] primaryKey, out byte[][] verificationKeys)
   {
      var primary = Interlocked.Exchange(ref _primaryKey, null);
      var verification = Interlocked.Exchange(ref _verificationKeys, null);

      if (primary is null || verification is null)
      {
         throw new InvalidOperationException("HMAC key material has already been consumed by an authenticator instance.");
      }

      primaryKey = primary;
      verificationKeys = verification;
   }

   public void CloneKeys(out byte[] primaryKey, out byte[][] verificationKeys)
   {
      var primary = Volatile.Read(ref _primaryKey);
      var verification = Volatile.Read(ref _verificationKeys);

      if (primary is null || verification is null)
      {
         throw new InvalidOperationException("HMAC key material has already been consumed by an authenticator instance.");
      }

      var clonedVerification = new byte[verification.Length][];

      for (var i = 0; i < verification.Length; i++)
      {
         clonedVerification[i] = [.. verification[i]];
      }

      primaryKey = clonedVerification[0];
      verificationKeys = clonedVerification;
   }

   private static byte[] ExtractPrimaryKey(HmacAuthOptions options)
   {
      if (!options.SecretKeyBytes.IsEmpty)
      {
         if (options.SecretKeyBytes.Length < HmacAuthOptions.MinimumSecretKeyBytes)
         {
            throw new ArgumentException(
               string.Create(
                  CultureInfo.InvariantCulture,
                  $"HMAC secret key bytes must be at least {HmacAuthOptions.MinimumSecretKeyBytes} bytes."),
               nameof(options));
         }

         return options.SecretKeyBytes.ToArray();
      }

      ArgumentException.ThrowIfNullOrWhiteSpace(options.SecretKey, nameof(options));

      var primaryBytes = Encoding.UTF8.GetBytes(options.SecretKey);

      if (primaryBytes.Length < HmacAuthOptions.MinimumSecretKeyBytes)
      {
         CryptographicOperations.ZeroMemory(primaryBytes);
         throw new ArgumentException(
            string.Create(
               CultureInfo.InvariantCulture,
               $"HMAC secret key must be at least {HmacAuthOptions.MinimumSecretKeyBytes} UTF-8 bytes."),
            nameof(options));
      }

      return primaryBytes;
   }
}
