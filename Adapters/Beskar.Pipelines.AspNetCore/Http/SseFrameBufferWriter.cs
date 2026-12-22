using System.Buffers;

namespace Beskar.Pipelines.AspNetCore.Http;

internal sealed class SseFrameBufferWriter : IBufferWriter<byte>, IDisposable
{
   private byte[]? _buffer;
   private int _written;

   public SseFrameBufferWriter(int initialCapacity = 256)
   {
      _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(64, initialCapacity));
   }

   public ReadOnlySpan<byte> WrittenSpan
   {
      get
      {
         var buffer = _buffer ?? throw new ObjectDisposedException(nameof(SseFrameBufferWriter));
         return buffer.AsSpan(0, _written);
      }
   }

   public void Reset()
   {
      ObjectDisposedException.ThrowIf(_buffer is null, this);
      _written = 0;
   }

   public void Advance(int count)
   {
      var buffer = _buffer ?? throw new ObjectDisposedException(nameof(SseFrameBufferWriter));
      ArgumentOutOfRangeException.ThrowIfNegative(count);

      if (_written > buffer.Length - count)
      {
         throw new InvalidOperationException("Cannot advance past the end of the SSE frame buffer.");
      }

      _written += count;
   }

   public Memory<byte> GetMemory(int sizeHint = 0)
   {
      var buffer = EnsureCapacity(sizeHint);
      return buffer.AsMemory(_written);
   }

   public Span<byte> GetSpan(int sizeHint = 0)
   {
      var buffer = EnsureCapacity(sizeHint);
      return buffer.AsSpan(_written);
   }

   public void Dispose()
   {
      var buffer = Interlocked.Exchange(ref _buffer, null);

      if (buffer is not null)
      {
         ArrayPool<byte>.Shared.Return(buffer);
      }
   }

   private byte[] EnsureCapacity(int sizeHint)
   {
      var buffer = _buffer ?? throw new ObjectDisposedException(nameof(SseFrameBufferWriter));
      ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);

      var needed = Math.Max(sizeHint, 1);

      if (buffer.Length - _written >= needed)
      {
         return buffer;
      }

      var minLength = (long)_written + needed;

      if (minLength > Array.MaxLength)
      {
         throw new InvalidOperationException("SSE frame exceeds maximum supported buffer capacity.");
      }

      var newSize = (int)Math.Min(Math.Max((long)buffer.Length * 2L, minLength), Array.MaxLength);
      var next = ArrayPool<byte>.Shared.Rent(newSize);

      buffer.AsSpan(0, _written).CopyTo(next);
      ArrayPool<byte>.Shared.Return(buffer);

      _buffer = next;
      return next;
   }
}
