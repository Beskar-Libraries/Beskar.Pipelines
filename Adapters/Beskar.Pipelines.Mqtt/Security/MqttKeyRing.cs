using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Beskar.Mqtt.Common.Builders.Common;
using Beskar.Mqtt.Protocol.Collections;
using Beskar.Pipelines.Mqtt.Options;

namespace Beskar.Pipelines.Mqtt.Security;

internal sealed class MqttKeyRing : IDisposable
{
   private readonly byte[] _primaryKey;
   private readonly byte[][] _verificationKeys;

   private int _keyState;
   private int _disposed;

   private MqttKeyRing(byte[] primaryKey, byte[][] verificationKeys)
   {
      _primaryKey = primaryKey;
      _verificationKeys = verificationKeys;
   }

   public static MqttKeyRing? CreateOptional(MqttPipelineOptions options, string paramName)
   {
      ArgumentNullException.ThrowIfNull(options, paramName);

      var primary = ExtractOptionalPrimaryKey(options, paramName);
      var prevStrings = options.PreviousHmacSecrets ?? [];
      var prevBytes = options.PreviousHmacSecretBytes ?? [];

      if (primary is null)
      {
         if (HasAnyConfiguredPreviousKey(prevStrings, prevBytes))
         {
            throw new ArgumentException(
               "PreviousHmacSecrets cannot be configured without a primary HmacSecret or HmacSecretBytes.",
               paramName);
         }

         return null;
      }

      var keys = BuildVerificationKeyList(primary, prevStrings, prevBytes, paramName);
      return new MqttKeyRing(primary, keys);
   }

   public static MqttKeyRing CreateRequired(MqttPipelineOptions options, string paramName)
   {
      var ring = CreateOptional(options, paramName);

      if (ring is null)
      {
         throw new ArgumentException(
            string.Create(
               CultureInfo.InvariantCulture,
               $"An HMAC secret of at least {MqttPipelineOptions.MinimumHmacSecretBytes} bytes is required."),
            paramName);
      }

      return ring;
   }

   public static MqttKeyRing CreateRequired(
      string hmacSecret,
      IReadOnlyList<string>? previousHmacSecrets,
      string paramName)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(hmacSecret, paramName);

      var primary = Encoding.UTF8.GetBytes(hmacSecret);

      if (primary.Length < MqttPipelineOptions.MinimumHmacSecretBytes)
      {
         CryptographicOperations.ZeroMemory(primary);
         throw new ArgumentException(
            string.Create(
               CultureInfo.InvariantCulture,
               $"MQTT HMAC secret must be at least {MqttPipelineOptions.MinimumHmacSecretBytes} UTF-8 bytes."),
            paramName);
      }

      var keys = new List<byte[]>(1 + (previousHmacSecrets?.Count ?? 0)) { primary };

      try
      {
         if (previousHmacSecrets is not null)
         {
            for (var i = 0; i < previousHmacSecrets.Count; i++)
            {
               var prev = previousHmacSecrets[i];

               if (string.IsNullOrWhiteSpace(prev))
               {
                  throw new ArgumentException(
                     "Previous MQTT HMAC secrets cannot be null or whitespace.",
                     nameof(previousHmacSecrets));
               }

               var bytes = Encoding.UTF8.GetBytes(prev);

               if (bytes.Length < MqttPipelineOptions.MinimumHmacSecretBytes)
               {
                  CryptographicOperations.ZeroMemory(bytes);
                  throw new ArgumentException(
                     string.Create(
                        CultureInfo.InvariantCulture,
                        $"Previous MQTT HMAC secrets must be at least {MqttPipelineOptions.MinimumHmacSecretBytes} UTF-8 bytes."),
                     nameof(previousHmacSecrets));
               }

               keys.Add(bytes);
            }
         }

         return new MqttKeyRing(primary, [.. keys]);
      }
      catch
      {
         ZeroKeyList(keys);
         throw;
      }
   }

   public bool TryWriteSignature(
      ReadOnlySpan<byte> topicUtf8,
      ReadOnlySpan<byte> payloadUtf8,
      UserPropertyListBuilder properties,
      ReadOnlySpan<byte> signatureHeaderUtf8,
      Span<byte> destination)
   {
      if (!TryAcquireKeyRead())
      {
         return false;
      }

      try
      {
         MqttPipelineSignature.WriteSignatureUtf8(
            topicUtf8,
            payloadUtf8,
            properties,
            signatureHeaderUtf8,
            _primaryKey,
            destination);

         return true;
      }
      finally
      {
         ReleaseKeyRead();
      }
   }

   public bool TryVerifySignature(
      ReadOnlySpan<char> topic,
      ReadOnlySpan<byte> payloadUtf8,
      UserPropertyCollection properties,
      ReadOnlySpan<byte> signatureHeaderUtf8,
      ReadOnlySpan<byte> candidateUtf8,
      out bool isDisposed)
   {
      if (!TryAcquireKeyRead())
      {
         isDisposed = true;
         return false;
      }

      isDisposed = false;

      try
      {
         return MqttPipelineSignature.VerifySignatureMultiKey(
            topic,
            payloadUtf8,
            properties,
            signatureHeaderUtf8,
            candidateUtf8,
            _verificationKeys);
      }
      finally
      {
         ReleaseKeyRead();
      }
   }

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

   private static byte[]? ExtractOptionalPrimaryKey(MqttPipelineOptions options, string paramName)
   {
      if (!options.HmacSecretBytes.IsEmpty)
      {
         if (options.HmacSecretBytes.Length < MqttPipelineOptions.MinimumHmacSecretBytes)
         {
            throw new ArgumentException(
               string.Create(
                  CultureInfo.InvariantCulture,
                  $"MQTT HMAC secret bytes must be at least {MqttPipelineOptions.MinimumHmacSecretBytes} bytes."),
               paramName);
         }

         return options.HmacSecretBytes.ToArray();
      }

      if (string.IsNullOrEmpty(options.HmacSecret))
      {
         return null;
      }

      if (string.IsNullOrWhiteSpace(options.HmacSecret))
      {
         throw new ArgumentException("MQTT HMAC secret cannot be whitespace.", paramName);
      }

      var primaryBytes = Encoding.UTF8.GetBytes(options.HmacSecret);

      if (primaryBytes.Length < MqttPipelineOptions.MinimumHmacSecretBytes)
      {
         CryptographicOperations.ZeroMemory(primaryBytes);
         throw new ArgumentException(
            string.Create(
               CultureInfo.InvariantCulture,
               $"MQTT HMAC secret must be at least {MqttPipelineOptions.MinimumHmacSecretBytes} UTF-8 bytes."),
            paramName);
      }

      return primaryBytes;
   }

   private static bool HasAnyConfiguredPreviousKey(string[] prevStrings, ReadOnlyMemory<byte>[] prevBytes)
   {
      for (var i = 0; i < prevStrings.Length; i++)
      {
         if (!string.IsNullOrEmpty(prevStrings[i]))
         {
            return true;
         }
      }

      for (var i = 0; i < prevBytes.Length; i++)
      {
         if (!prevBytes[i].IsEmpty)
         {
            return true;
         }
      }

      return false;
   }

   private static byte[][] BuildVerificationKeyList(
      byte[] primaryKey,
      string[] prevStrings,
      ReadOnlyMemory<byte>[] prevBytes,
      string paramName)
   {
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

            if (candidate.Length < MqttPipelineOptions.MinimumHmacSecretBytes)
            {
               throw new ArgumentException(
                  string.Create(
                     CultureInfo.InvariantCulture,
                     $"Previous MQTT HMAC secret bytes must be at least {MqttPipelineOptions.MinimumHmacSecretBytes} bytes."),
                  paramName);
            }

            keys.Add(candidate.ToArray());
         }

         for (var i = 0; i < prevStrings.Length; i++)
         {
            var prev = prevStrings[i];

            if (string.IsNullOrEmpty(prev))
            {
               continue;
            }

            if (string.IsNullOrWhiteSpace(prev))
            {
               throw new ArgumentException("Previous MQTT HMAC secrets cannot be whitespace.", paramName);
            }

            var bytes = Encoding.UTF8.GetBytes(prev);

            if (bytes.Length < MqttPipelineOptions.MinimumHmacSecretBytes)
            {
               CryptographicOperations.ZeroMemory(bytes);
               throw new ArgumentException(
                  string.Create(
                     CultureInfo.InvariantCulture,
                     $"Previous MQTT HMAC secrets must be at least {MqttPipelineOptions.MinimumHmacSecretBytes} UTF-8 bytes."),
                  paramName);
            }

            keys.Add(bytes);
         }

         return [.. keys];
      }
      catch
      {
         ZeroKeyList(keys);
         throw;
      }
   }

   private static void ZeroKeyList(List<byte[]> keys)
   {
      for (var i = 0; i < keys.Count; i++)
      {
         CryptographicOperations.ZeroMemory(keys[i]);
      }
   }
}
