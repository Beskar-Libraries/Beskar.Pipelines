using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Beskar.Memory.Owners;
using Beskar.Mqtt.Protocol.Collections;
using Beskar.Mqtt.Protocol.Enums;

namespace Beskar.Pipelines.Mqtt.Security;

internal static class MqttPipelineSignature
{
   public const int SignatureUtf8Length = 7 + 64;

   public static void WriteSignatureUtf8(
      ReadOnlySpan<byte> topicUtf8,
      ReadOnlySpan<byte> payloadUtf8,
      ReadOnlySpan<byte> hmacKey,
      Span<byte> destination)
   {
      Span<byte> hash = stackalloc byte[32];

      try
      {
         ComputeTopicBoundHmac(topicUtf8, payloadUtf8, hmacKey, hash);
         "sha256="u8.CopyTo(destination);
         Convert.TryToHexStringLower(hash, destination[7..], out _);
      }
      finally
      {
         CryptographicOperations.ZeroMemory(hash);
      }
   }

   public static bool VerifySignature(
      ReadOnlySpan<char> topic,
      ReadOnlySpan<byte> payloadUtf8,
      ReadOnlySpan<byte> candidateUtf8,
      ReadOnlySpan<byte> hmacKey)
   {
      if (candidateUtf8.Length != SignatureUtf8Length)
      {
         return false;
      }

      var maxTopicBytes = Encoding.UTF8.GetMaxByteCount(topic.Length);
      Span<byte> expected = stackalloc byte[SignatureUtf8Length];

      try
      {
         if (maxTopicBytes <= 256)
         {
            Span<byte> topicBuf = stackalloc byte[maxTopicBytes];
            var written = Encoding.UTF8.GetBytes(topic, topicBuf);
            WriteSignatureUtf8(topicBuf[..written], payloadUtf8, hmacKey, expected);
         }
         else
         {
            using var rented = new SpanOwner<byte>(maxTopicBytes, clearArray: false);
            var written = Encoding.UTF8.GetBytes(topic, rented.Span);
            WriteSignatureUtf8(rented.Span[..written], payloadUtf8, hmacKey, expected);
         }

         return CryptographicOperations.FixedTimeEquals(expected, candidateUtf8);
      }
      finally
      {
         CryptographicOperations.ZeroMemory(expected);
      }
   }

   public static bool TryGetUserPropertyValue(
      UserPropertyCollection properties,
      ReadOnlySpan<byte> keyUtf8,
      out ReadOnlyMemory<byte> value,
      out bool isDuplicate)
   {
      value = ReadOnlyMemory<byte>.Empty;
      isDuplicate = false;

      if (keyUtf8.IsEmpty)
      {
         return false;
      }

      var found = false;
      var enumerator = properties.GetDirectEnumerator();

      while (enumerator.MoveNext())
      {
         var current = enumerator.Current;

         if (current.Identifier != PropertyIdentifier.UserProperty)
         {
            continue;
         }

         var userProp = current.AsUserProperty();

         if (!SequenceEqualsAsciiIgnoreCase(userProp.KeyBytes, keyUtf8))
         {
            continue;
         }

         if (found)
         {
            value = ReadOnlyMemory<byte>.Empty;
            isDuplicate = true;
            return false;
         }

         value = userProp.ValueBytes.IsSingleSegment
            ? userProp.ValueBytes.First
            : userProp.ValueBytes.ToArray();

         found = true;
      }

      return found;
   }

   public static bool TryGetUserPropertyString(
      UserPropertyCollection properties,
      ReadOnlySpan<byte> keyUtf8,
      out string? value)
   {
      if (TryGetUserPropertyValue(properties, keyUtf8, out var raw, out _))
      {
         value = Encoding.UTF8.GetString(raw.Span);
         return true;
      }

      value = null;
      return false;
   }

   public static string NormalizePrefix(string topicPrefix, string paramName)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(topicPrefix, paramName);

      var trimmed = topicPrefix.Trim('/');

      if (string.IsNullOrWhiteSpace(trimmed) || ContainsInvalidTopicChars(trimmed.AsSpan(), allowSlash: true))
      {
         throw new ArgumentException("TopicPrefix must be a valid non-wildcard MQTT topic prefix.", paramName);
      }

      return trimmed;
   }

   public static bool ContainsInvalidTopicChars(ReadOnlySpan<char> value, bool allowSlash)
   {
      for (var i = 0; i < value.Length; i++)
      {
         var c = value[i];

         if (c is '+' or '#' or '\0' || char.IsControl(c))
         {
            return true;
         }

         if (!allowSlash && c == '/')
         {
            return true;
         }
      }

      return false;
   }

   private static void ComputeTopicBoundHmac(
      ReadOnlySpan<byte> topicUtf8,
      ReadOnlySpan<byte> payloadUtf8,
      ReadOnlySpan<byte> hmacKey,
      Span<byte> destination)
   {
      var totalLength = topicUtf8.Length + 1 + payloadUtf8.Length;

      if (totalLength <= 512)
      {
         Span<byte> input = stackalloc byte[totalLength];
         topicUtf8.CopyTo(input);
         input[topicUtf8.Length] = 0;
         payloadUtf8.CopyTo(input[(topicUtf8.Length + 1)..]);

         HMACSHA256.HashData(hmacKey, input, destination);
         return;
      }

      using var rented = new SpanOwner<byte>(totalLength, clearArray: false);
      var span = rented.Span;

      topicUtf8.CopyTo(span);
      span[topicUtf8.Length] = 0;
      payloadUtf8.CopyTo(span[(topicUtf8.Length + 1)..]);

      HMACSHA256.HashData(hmacKey, span, destination);
   }

   internal static bool SequenceEqualsAsciiIgnoreCase(
      ReadOnlySequence<byte> sequence,
      ReadOnlySpan<byte> target)
   {
      if (sequence.Length != target.Length)
      {
         return false;
      }

      if (sequence.IsSingleSegment)
      {
         return SpanEqualsAsciiIgnoreCase(sequence.FirstSpan, target);
      }

      var offset = 0;

      foreach (var segment in sequence)
      {
         var span = segment.Span;

         if (!SpanEqualsAsciiIgnoreCase(span, target.Slice(offset, span.Length)))
         {
            return false;
         }

         offset += span.Length;
      }

      return true;
   }

   private static bool SpanEqualsAsciiIgnoreCase(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
   {
      for (var i = 0; i < left.Length; i++)
      {
         var a = left[i];
         var b = right[i];

         if (a == b)
         {
            continue;
         }

         if (a is >= (byte)'A' and <= (byte)'Z')
         {
            a = (byte)(a + 32);
         }

         if (b is >= (byte)'A' and <= (byte)'Z')
         {
            b = (byte)(b + 32);
         }

         if (a != b)
         {
            return false;
         }
      }

      return true;
   }
}
