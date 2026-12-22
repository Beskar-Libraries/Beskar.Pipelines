using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Beskar.Memory.Owners;
using Beskar.Mqtt.Common.Builders.Common;
using Beskar.Mqtt.Protocol.Collections;
using Beskar.Mqtt.Protocol.Enums;

namespace Beskar.Pipelines.Mqtt.Security;

internal static class MqttPipelineSignature
{
   public const int SignatureUtf8Length = 7 + 64;
   internal const int MaxUserPropertyCount = 128;
   internal const int MaxUserPropertyTotalBytes = 65_536;

   private static ReadOnlySpan<byte> CanonicalDomainPrefix => "beskar-mqtt-v3\0"u8;

   public static void WriteSignatureUtf8(
      ReadOnlySpan<byte> topicUtf8,
      ReadOnlySpan<byte> payloadUtf8,
      ReadOnlySpan<byte> hmacKey,
      Span<byte> destination)
   {
      Span<byte> hash = stackalloc byte[32];

      try
      {
         ComputeCanonicalHmac(topicUtf8, payloadUtf8, [], [], hmacKey, hash);
         FormatSignatureUtf8(hash, destination);
      }
      finally
      {
         CryptographicOperations.ZeroMemory(hash);
      }
   }

   public static void WriteSignatureUtf8(
      ReadOnlySpan<byte> topicUtf8,
      ReadOnlySpan<byte> payloadUtf8,
      UserPropertyListBuilder properties,
      ReadOnlySpan<byte> signatureHeaderUtf8,
      ReadOnlySpan<byte> hmacKey,
      Span<byte> destination)
   {
      Span<byte> stackPropBytes = stackalloc byte[512];
      Span<CanonicalUserPropertySlice> stackSlices = stackalloc CanonicalUserPropertySlice[16];
      byte[]? rentedPropBytes = null;
      CanonicalUserPropertySlice[]? rentedSlices = null;
      Span<byte> hash = stackalloc byte[32];

      try
      {
         var byteSpan = stackPropBytes;
         var sliceSpan = stackSlices;
         var byteCount = 0;
         var sliceCount = 0;

         foreach (var prop in properties)
         {
            if (SpanEqualsAsciiIgnoreCase(prop.KeyUtf8Bytes, signatureHeaderUtf8))
            {
               continue;
            }

            AppendSlice(
               prop.KeyUtf8Bytes,
               prop.ValueBytes,
               ref byteSpan,
               ref rentedPropBytes,
               ref byteCount,
               ref sliceSpan,
               ref rentedSlices,
               ref sliceCount);
         }

         var activeSlices = sliceSpan[..sliceCount];
         var activeBytes = byteSpan[..byteCount];
         SortSlices(activeSlices, activeBytes);

         ComputeCanonicalHmac(topicUtf8, payloadUtf8, activeBytes, activeSlices, hmacKey, hash);
         FormatSignatureUtf8(hash, destination);
      }
      finally
      {
         CryptographicOperations.ZeroMemory(hash);
         CryptographicOperations.ZeroMemory(stackPropBytes);

         if (rentedPropBytes is not null)
         {
            CryptographicOperations.ZeroMemory(rentedPropBytes);
            ArrayPool<byte>.Shared.Return(rentedPropBytes);
         }

         if (rentedSlices is not null)
         {
            ArrayPool<CanonicalUserPropertySlice>.Shared.Return(rentedSlices);
         }
      }
   }

   public static bool VerifySignature(
      ReadOnlySpan<char> topic,
      ReadOnlySpan<byte> payloadUtf8,
      ReadOnlySpan<byte> candidateUtf8,
      ReadOnlySpan<byte> hmacKey)
   {
      if (candidateUtf8.Length != SignatureUtf8Length || topic.IsEmpty || topic.Contains('\0'))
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

   public static bool VerifySignatureMultiKey(
      ReadOnlySpan<char> topic,
      ReadOnlySpan<byte> payloadUtf8,
      UserPropertyCollection properties,
      ReadOnlySpan<byte> signatureHeaderUtf8,
      ReadOnlySpan<byte> candidateUtf8,
      byte[][] verificationKeys)
   {
      if (candidateUtf8.Length != SignatureUtf8Length
         || topic.IsEmpty
         || topic.Contains('\0')
         || verificationKeys.Length == 0)
      {
         return false;
      }

      Span<byte> stackPropBytes = stackalloc byte[512];
      Span<CanonicalUserPropertySlice> stackSlices = stackalloc CanonicalUserPropertySlice[16];
      byte[]? rentedPropBytes = null;
      CanonicalUserPropertySlice[]? rentedSlices = null;
      byte[]? rentedTopicBytes = null;
      Span<byte> hash = stackalloc byte[32];
      Span<byte> expected = stackalloc byte[SignatureUtf8Length];

      try
      {
         var byteSpan = stackPropBytes;
         var sliceSpan = stackSlices;
         var byteCount = 0;
         var sliceCount = 0;

         var enumerator = properties.GetDirectEnumerator();

         while (enumerator.MoveNext())
         {
            var current = enumerator.Current;

            if (current.Identifier != PropertyIdentifier.UserProperty)
            {
               continue;
            }

            var userProp = current.AsUserProperty();

            if (SequenceEqualsAsciiIgnoreCase(userProp.KeyBytes, signatureHeaderUtf8))
            {
               continue;
            }

            if (sliceCount >= MaxUserPropertyCount)
            {
               return false;
            }

            var entryBytes = userProp.KeyBytes.Length + userProp.ValueBytes.Length;

            if (entryBytes > MaxUserPropertyTotalBytes - byteCount)
            {
               return false;
            }

            AppendSequenceSlice(
               userProp.KeyBytes,
               userProp.ValueBytes,
               ref byteSpan,
               ref rentedPropBytes,
               ref byteCount,
               ref sliceSpan,
               ref rentedSlices,
               ref sliceCount);
         }

         var activeSlices = sliceSpan[..sliceCount];
         var activeBytes = byteSpan[..byteCount];
         SortSlices(activeSlices, activeBytes);

         var maxTopicBytes = Encoding.UTF8.GetMaxByteCount(topic.Length);
         Span<byte> stackTopicBytes = stackalloc byte[256];
         ReadOnlySpan<byte> topicUtf8 = stackTopicBytes;

         if (maxTopicBytes <= stackTopicBytes.Length)
         {
            var written = Encoding.UTF8.GetBytes(topic, stackTopicBytes);
            topicUtf8 = stackTopicBytes[..written];
         }
         else
         {
            rentedTopicBytes = ArrayPool<byte>.Shared.Rent(maxTopicBytes);
            var written = Encoding.UTF8.GetBytes(topic, rentedTopicBytes);
            topicUtf8 = rentedTopicBytes.AsSpan(0, written);
         }

         var matched = 0;

         for (var i = 0; i < verificationKeys.Length; i++)
         {
            ComputeCanonicalHmac(topicUtf8, payloadUtf8, activeBytes, activeSlices, verificationKeys[i], hash);
            FormatSignatureUtf8(hash, expected);
            matched |= CryptographicOperations.FixedTimeEquals(expected, candidateUtf8) ? 1 : 0;
         }

         return matched != 0;
      }
      finally
      {
         CryptographicOperations.ZeroMemory(hash);
         CryptographicOperations.ZeroMemory(expected);
         CryptographicOperations.ZeroMemory(stackPropBytes);

         if (rentedPropBytes is not null)
         {
            CryptographicOperations.ZeroMemory(rentedPropBytes);
            ArrayPool<byte>.Shared.Return(rentedPropBytes);
         }

         if (rentedSlices is not null)
         {
            ArrayPool<CanonicalUserPropertySlice>.Shared.Return(rentedSlices);
         }

         if (rentedTopicBytes is not null)
         {
            ArrayPool<byte>.Shared.Return(rentedTopicBytes);
         }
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

   public static bool TryGetValidatedUserPropertyString(
      UserPropertyCollection properties,
      ReadOnlySpan<byte> keyUtf8,
      int maxChars,
      out string? value,
      out bool isInvalid)
   {
      value = null;
      isInvalid = false;

      if (!TryGetUserPropertyValue(properties, keyUtf8, out var raw, out var isDuplicate))
      {
         isInvalid = isDuplicate;
         return false;
      }

      if (raw.Length > maxChars * 4)
      {
         isInvalid = true;
         return false;
      }

      var decoded = Encoding.UTF8.GetString(raw.Span);

      if (decoded.Length > maxChars || ContainsControlOrNull(decoded.AsSpan()))
      {
         isInvalid = true;
         return false;
      }

      value = decoded;
      return true;
   }

   public static string NormalizeSignatureHeaderName(string? signatureHeaderName, string paramName)
   {
      if (string.IsNullOrWhiteSpace(signatureHeaderName))
      {
         return "x-beskar-signature";
      }

      if (ContainsControlOrNull(signatureHeaderName.AsSpan()))
      {
         throw new ArgumentException("SignatureHeaderName cannot contain control or null characters.", paramName);
      }

      if (signatureHeaderName.StartsWith("pipeline.", StringComparison.OrdinalIgnoreCase))
      {
         throw new ArgumentException("SignatureHeaderName cannot use the reserved 'pipeline.' prefix.", paramName);
      }

      return signatureHeaderName;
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

   public static bool IsValidTopicFilter(ReadOnlySpan<char> filter)
   {
      if (filter.IsEmpty)
      {
         return false;
      }

      for (var i = 0; i < filter.Length; i++)
      {
         var c = filter[i];

         if (c == '\0' || char.IsControl(c))
         {
            return false;
         }

         if (c == '#')
         {
            if (i != filter.Length - 1 || (i > 0 && filter[i - 1] != '/'))
            {
               return false;
            }
         }
         else if (c == '+')
         {
            if ((i > 0 && filter[i - 1] != '/') || (i + 1 < filter.Length && filter[i + 1] != '/'))
            {
               return false;
            }
         }
      }

      return true;
   }

   public static bool ContainsControlOrNull(ReadOnlySpan<char> value)
   {
      for (var i = 0; i < value.Length; i++)
      {
         if (value[i] == '\0' || char.IsControl(value[i]))
         {
            return true;
         }
      }

      return false;
   }

   public static bool IsValidPrintableAsciiToken(ReadOnlySpan<byte> value, int maxLength)
   {
      if (value.IsEmpty || value.Length > maxLength)
      {
         return false;
      }

      for (var i = 0; i < value.Length; i++)
      {
         var b = value[i];

         if (b is < 0x21 or > 0x7E)
         {
            return false;
         }
      }

      return true;
   }

   private static void ComputeCanonicalHmac(
      ReadOnlySpan<byte> topicUtf8,
      ReadOnlySpan<byte> payloadUtf8,
      ReadOnlySpan<byte> propertyBytes,
      ReadOnlySpan<CanonicalUserPropertySlice> propertySlices,
      ReadOnlySpan<byte> hmacKey,
      Span<byte> destination)
   {
      Span<byte> lenBuf = stackalloc byte[4];

      using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, hmacKey);

      hmac.AppendData(CanonicalDomainPrefix);

      BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)topicUtf8.Length);
      hmac.AppendData(lenBuf);
      hmac.AppendData(topicUtf8);

      BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)payloadUtf8.Length);
      hmac.AppendData(lenBuf);
      hmac.AppendData(payloadUtf8);

      BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)propertySlices.Length);
      hmac.AppendData(lenBuf);

      for (var i = 0; i < propertySlices.Length; i++)
      {
         var slice = propertySlices[i];

         BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)slice.KeyLength);
         hmac.AppendData(lenBuf);
         hmac.AppendData(propertyBytes.Slice(slice.KeyOffset, slice.KeyLength));

         BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)slice.ValueLength);
         hmac.AppendData(lenBuf);
         hmac.AppendData(propertyBytes.Slice(slice.ValueOffset, slice.ValueLength));
      }

      hmac.GetCurrentHash(destination);
   }

   private static void FormatSignatureUtf8(ReadOnlySpan<byte> hash, Span<byte> destination)
   {
      "sha256="u8.CopyTo(destination);
      Convert.TryToHexStringLower(hash, destination[7..], out _);
   }

   private static void AppendSlice(
      ReadOnlySpan<byte> key,
      ReadOnlySpan<byte> value,
      ref Span<byte> byteSpan,
      ref byte[]? rentedBytes,
      ref int byteCount,
      ref Span<CanonicalUserPropertySlice> sliceSpan,
      ref CanonicalUserPropertySlice[]? rentedSlices,
      ref int sliceCount)
   {
      var neededBytes = key.Length + value.Length;
      EnsureByteCapacity(neededBytes, ref byteSpan, ref rentedBytes, byteCount);
      EnsureSliceCapacity(ref sliceSpan, ref rentedSlices, sliceCount);

      var keyOffset = byteCount;
      key.CopyTo(byteSpan[keyOffset..]);
      byteCount += key.Length;

      var valueOffset = byteCount;
      value.CopyTo(byteSpan[valueOffset..]);
      byteCount += value.Length;

      sliceSpan[sliceCount++] = new CanonicalUserPropertySlice(keyOffset, key.Length, valueOffset, value.Length);
   }

   private static void AppendSequenceSlice(
      ReadOnlySequence<byte> key,
      ReadOnlySequence<byte> value,
      ref Span<byte> byteSpan,
      ref byte[]? rentedBytes,
      ref int byteCount,
      ref Span<CanonicalUserPropertySlice> sliceSpan,
      ref CanonicalUserPropertySlice[]? rentedSlices,
      ref int sliceCount)
   {
      var keyLen = (int)key.Length;
      var valLen = (int)value.Length;

      EnsureByteCapacity(keyLen + valLen, ref byteSpan, ref rentedBytes, byteCount);
      EnsureSliceCapacity(ref sliceSpan, ref rentedSlices, sliceCount);

      var keyOffset = byteCount;
      key.CopyTo(byteSpan[keyOffset..]);
      byteCount += keyLen;

      var valueOffset = byteCount;
      value.CopyTo(byteSpan[valueOffset..]);
      byteCount += valLen;

      sliceSpan[sliceCount++] = new CanonicalUserPropertySlice(keyOffset, keyLen, valueOffset, valLen);
   }

   private static void EnsureByteCapacity(
      int additionalBytes,
      ref Span<byte> byteSpan,
      ref byte[]? rentedBytes,
      int byteCount)
   {
      if (byteSpan.Length - byteCount >= additionalBytes)
      {
         return;
      }

      var minRequired = (long)byteCount + additionalBytes;

      if (minRequired > Array.MaxLength)
      {
         throw new InvalidOperationException("User properties exceed the maximum supported buffer size.");
      }

      var newSize = (int)Math.Min(Math.Max((long)byteSpan.Length * 2L, minRequired), Array.MaxLength);
      var next = ArrayPool<byte>.Shared.Rent(newSize);

      byteSpan[..byteCount].CopyTo(next);

      if (rentedBytes is not null)
      {
         CryptographicOperations.ZeroMemory(rentedBytes);
         ArrayPool<byte>.Shared.Return(rentedBytes);
      }

      rentedBytes = next;
      byteSpan = next;
   }

   private static void EnsureSliceCapacity(
      ref Span<CanonicalUserPropertySlice> sliceSpan,
      ref CanonicalUserPropertySlice[]? rentedSlices,
      int sliceCount)
   {
      if (sliceCount < sliceSpan.Length)
      {
         return;
      }

      var next = ArrayPool<CanonicalUserPropertySlice>.Shared.Rent(sliceSpan.Length * 2);
      sliceSpan[..sliceCount].CopyTo(next);

      if (rentedSlices is not null)
      {
         ArrayPool<CanonicalUserPropertySlice>.Shared.Return(rentedSlices);
      }

      rentedSlices = next;
      sliceSpan = next;
   }

   private static void SortSlices(Span<CanonicalUserPropertySlice> slices, ReadOnlySpan<byte> data)
   {
      var count = slices.Length;

      if (count <= 1)
      {
         return;
      }

      if (count <= 16)
      {
         for (var i = 1; i < count; i++)
         {
            var current = slices[i];
            var j = i - 1;

            while (j >= 0 && CompareSlices(slices[j], current, data) > 0)
            {
               slices[j + 1] = slices[j];
               j--;
            }

            slices[j + 1] = current;
         }

         return;
      }

      for (var i = (count / 2) - 1; i >= 0; i--)
      {
         SiftDown(slices, i, count, data);
      }

      for (var end = count - 1; end > 0; end--)
      {
         (slices[0], slices[end]) = (slices[end], slices[0]);
         SiftDown(slices, 0, end, data);
      }
   }

   private static void SiftDown(
      Span<CanonicalUserPropertySlice> slices,
      int root,
      int count,
      ReadOnlySpan<byte> data)
   {
      while (true)
      {
         var left = (root * 2) + 1;

         if (left >= count)
         {
            return;
         }

         var largest = left;
         var right = left + 1;

         if (right < count && CompareSlices(slices[right], slices[left], data) > 0)
         {
            largest = right;
         }

         if (CompareSlices(slices[largest], slices[root], data) <= 0)
         {
            return;
         }

         (slices[root], slices[largest]) = (slices[largest], slices[root]);
         root = largest;
      }
   }

   private static int CompareSlices(
      CanonicalUserPropertySlice left,
      CanonicalUserPropertySlice right,
      ReadOnlySpan<byte> data)
   {
      var keyComparison = data.Slice(left.KeyOffset, left.KeyLength)
         .SequenceCompareTo(data.Slice(right.KeyOffset, right.KeyLength));

      if (keyComparison != 0)
      {
         return keyComparison;
      }

      return data.Slice(left.ValueOffset, left.ValueLength)
         .SequenceCompareTo(data.Slice(right.ValueOffset, right.ValueLength));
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
      if (left.Length != right.Length)
      {
         return false;
      }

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
