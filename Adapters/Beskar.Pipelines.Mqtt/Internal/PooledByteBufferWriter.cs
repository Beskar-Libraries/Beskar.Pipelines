using System.Buffers;

namespace Beskar.Pipelines.Mqtt.Internal;

internal sealed class PooledByteBufferWriter : IBufferWriter<byte>, IDisposable
{
   private byte[] _buffer;
   private int _index;

   public PooledByteBufferWriter(int initialCapacity = 512)
   {
      _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(64, initialCapacity));
   }

   public ReadOnlyMemory<byte> WrittenMemory => _buffer.AsMemory(0, _index);

   public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _index);

   public void Advance(int count)
   {
      ArgumentOutOfRangeException.ThrowIfNegative(count);

      if (_index > _buffer.Length - count)
      {
         throw new InvalidOperationException("Cannot advance past the end of the rented buffer.");
      }

      _index += count;
   }

   public Memory<byte> GetMemory(int sizeHint = 0)
   {
      EnsureCapacity(sizeHint);
      return _buffer.AsMemory(_index);
   }

   public Span<byte> GetSpan(int sizeHint = 0)
   {
      EnsureCapacity(sizeHint);
      return _buffer.AsSpan(_index);
   }

   public void Dispose()
   {
      var buffer = Interlocked.Exchange(ref _buffer!, null);

      if (buffer is not null)
      {
         ArrayPool<byte>.Shared.Return(buffer);
      }
   }

   private void EnsureCapacity(int sizeHint)
   {
      var required = Math.Max(sizeHint, 1);

      if (_buffer.Length - _index >= required)
      {
         return;
      }

      var newSize = Math.Max(_buffer.Length * 2, _index + required);
      var next = ArrayPool<byte>.Shared.Rent(newSize);

      _buffer.AsSpan(0, _index).CopyTo(next);
      ArrayPool<byte>.Shared.Return(_buffer);
      _buffer = next;
   }
}
