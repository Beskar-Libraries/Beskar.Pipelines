using System.Buffers;

namespace Beskar.Pipelines.Mqtt.Tests.Fixtures;

internal sealed class ByteSequenceSegment : ReadOnlySequenceSegment<byte>
{
   public ByteSequenceSegment(ReadOnlyMemory<byte> memory)
   {
      Memory = memory;
   }

   public ByteSequenceSegment Append(ReadOnlyMemory<byte> memory)
   {
      var next = new ByteSequenceSegment(memory)
      {
         RunningIndex = RunningIndex + Memory.Length
      };

      Next = next;
      return next;
   }
}
