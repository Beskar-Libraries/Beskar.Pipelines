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
               $"Previous HMAC secret key bytes must be at least {HmacAuthOptions.MinimumSecretKeyBytes} bytes.",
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
            throw new ArgumentException(
               $"Previous HMAC secret keys must be at least {HmacAuthOptions.MinimumSecretKeyBytes} UTF-8 bytes.",
               nameof(options));
         }

         keys.Add(bytes);
      }

      return new HmacKeyMaterial(primaryKey, [.. keys]);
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

   private static byte[] ExtractPrimaryKey(HmacAuthOptions options)
   {
      if (!options.SecretKeyBytes.IsEmpty)
      {
         if (options.SecretKeyBytes.Length < HmacAuthOptions.MinimumSecretKeyBytes)
         {
            throw new ArgumentException(
               $"HMAC secret key bytes must be at least {HmacAuthOptions.MinimumSecretKeyBytes} bytes.",
               nameof(options));
         }

         return options.SecretKeyBytes.ToArray();
      }

      ArgumentException.ThrowIfNullOrWhiteSpace(options.SecretKey, nameof(options));

      var primaryBytes = Encoding.UTF8.GetBytes(options.SecretKey);

      if (primaryBytes.Length < HmacAuthOptions.MinimumSecretKeyBytes)
      {
         throw new ArgumentException(
            $"HMAC secret key must be at least {HmacAuthOptions.MinimumSecretKeyBytes} UTF-8 bytes.",
            nameof(options));
      }

      return primaryBytes;
   }
}
