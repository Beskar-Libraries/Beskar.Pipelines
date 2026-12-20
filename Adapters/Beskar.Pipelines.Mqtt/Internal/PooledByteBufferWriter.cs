using System.Buffers;
using System.Security.Cryptography;

namespace Beskar.Pipelines.Mqtt.Internal;

internal sealed class PooledByteBufferWriter : IBufferWriter<byte>, IDisposable
{
   private const int WriterChunkHeadroom = 4096;

   private readonly int _maxCapacity;

   private byte[]? _buffer;
   private int _index;

   public PooledByteBufferWriter(int initialCapacity = 512, int maxCapacity = int.MaxValue)
   {
      ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCapacity);

      _maxCapacity = maxCapacity;
      var maxInitial = (int)Math.Min((long)maxCapacity + WriterChunkHeadroom, Array.MaxLength);
      var clampedInitial = Math.Min(Math.Max(64, initialCapacity), maxInitial);
      _buffer = ArrayPool<byte>.Shared.Rent(clampedInitial);
   }

   public ReadOnlyMemory<byte> WrittenMemory
   {
      get
      {
         var buffer = _buffer;
         ObjectDisposedException.ThrowIf(buffer is null, this);
         return buffer.AsMemory(0, _index);
      }
   }

   public ReadOnlySpan<byte> WrittenSpan
   {
      get
      {
         var buffer = _buffer;
         ObjectDisposedException.ThrowIf(buffer is null, this);
         return buffer.AsSpan(0, _index);
      }
   }

   public void Advance(int count)
   {
      var buffer = _buffer;
      ObjectDisposedException.ThrowIf(buffer is null, this);
      ArgumentOutOfRangeException.ThrowIfNegative(count);

      if (count > buffer.Length - _index)
      {
         throw new InvalidOperationException("Cannot advance past the end of the rented buffer.");
      }

      if ((long)_index + count > _maxCapacity)
      {
         throw new InvalidOperationException("Cannot advance past the maximum permitted buffer capacity.");
      }

      _index += count;
   }

   public Memory<byte> GetMemory(int sizeHint = 0)
   {
      var buffer = EnsureCapacity(sizeHint);
      return buffer.AsMemory(_index);
   }

   public Span<byte> GetSpan(int sizeHint = 0)
   {
      var buffer = EnsureCapacity(sizeHint);
      return buffer.AsSpan(_index);
   }

   public void Dispose()
   {
      var buffer = Interlocked.Exchange(ref _buffer, null);

      if (buffer is not null)
      {
         CryptographicOperations.ZeroMemory(buffer);
         ArrayPool<byte>.Shared.Return(buffer);
      }
   }

   private byte[] EnsureCapacity(int sizeHint)
   {
      var buffer = _buffer;
      ObjectDisposedException.ThrowIf(buffer is null, this);
      ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);

      var required = Math.Max(sizeHint, 1);
      var minRequired = (long)_index + required;
      var maxAllocation = Math.Min((long)_maxCapacity + WriterChunkHeadroom, Array.MaxLength);

      if (_index >= _maxCapacity || minRequired > maxAllocation)
      {
         throw new InvalidOperationException("Payload exceeds the maximum permitted buffer capacity.");
      }

      if (minRequired > Array.MaxLength)
      {
         throw new InvalidOperationException("Requested buffer size exceeds the maximum supported array length.");
      }

      if (buffer.Length - _index >= required)
      {
         return buffer;
      }

      var doubled = (long)buffer.Length * 2L;
      var target = Math.Min(Math.Max(doubled, minRequired), maxAllocation);
      var newSize = (int)Math.Max(target, minRequired);
      var next = ArrayPool<byte>.Shared.Rent(newSize);

      buffer.AsSpan(0, _index).CopyTo(next);

      CryptographicOperations.ZeroMemory(buffer);
      ArrayPool<byte>.Shared.Return(buffer);

      _buffer = next;
      return next;
   }
}
