using Beskar.Pipelines.Generator.Helpers.Code;
using Beskar.Pipelines.Generator.Helpers.Diagnostics;
using Beskar.Pipelines.Generator.Helpers.Memory;

namespace Beskar.Pipelines.Generator.Tests;

public sealed class GeneratorHelpersUnitTests
{
   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(16)]
   [Arguments(512)]
   public async Task SpanOwnerAllocatesClearsAndDisposesIdempotently(int size)
   {
      var (len, spanLen, allZero, threwAfterDispose) = ExerciseSpanOwner(size);

      await Assert.That(len).IsEqualTo(size);
      await Assert.That(spanLen).IsEqualTo(size);
      await Assert.That(allZero).IsTrue();
      await Assert.That(threwAfterDispose).IsTrue();
   }

   [Test]
   public async Task SpanOwnerRejectsNegativeSizeAndWrapsExternalSpan()
   {
      var (threwNegative, wrappedLen, writtenVal) = ExerciseSpanOwnerEdge();

      await Assert.That(threwNegative).IsTrue();
      await Assert.That(wrappedLen).IsEqualTo(4);
      await Assert.That(writtenVal).IsEqualTo(77);
   }

   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(64)]
   [Arguments(1024)]
   public async Task MemoryOwnerAllocatesClearsAndThrowsAfterDispose(int size)
   {
      var owner = new MemoryOwner<int>(size, clearArray: true);
      var len = owner.Length;
      var spanLen = owner.Span.Length;

      owner.Dispose();
      owner.Dispose();

      var threwSpan = false;

      try
      {
         _ = owner.Span;
      }
      catch (ObjectDisposedException)
      {
         threwSpan = true;
      }

      await Assert.That(len).IsEqualTo(size);
      await Assert.That(spanLen).IsEqualTo(size);
      await Assert.That(threwSpan).IsTrue();
   }

   [Test]
   public async Task MemoryOwnerRejectsNegativeSize()
   {
      await Assert.That(() => new MemoryOwner<byte>(-5)).Throws<ArgumentOutOfRangeException>();
   }

   [Test]
   [Arguments(4, 100)]
   [Arguments(8, 500)]
   [Arguments(16, 1500)]
   public async Task BufferWriterGrowsAcrossStackAndPooledBuffersAndSupportsAcquireSpan(int initialCap, int writeCount)
   {
      var (peekLen, finalPos, endsWithXyz, threwDisposed) = ExerciseBufferWriter(initialCap, writeCount);

      await Assert.That(peekLen).IsEqualTo(2);
      await Assert.That(finalPos).IsEqualTo(writeCount + 3);
      await Assert.That(endsWithXyz).IsTrue();
      await Assert.That(threwDisposed).IsTrue();
   }

   [Test]
   public async Task BufferWriterHeapConstructorWritesAndGrowsCleanly()
   {
      var (pos, last) = ExerciseHeapBufferWriter();

      await Assert.That(pos).IsEqualTo(40);
      await Assert.That(last).IsEqualTo(39);
   }

   [Test]
   public async Task SequenceArrayImplementsValueEqualityHashCodeEnumerationAndConversions()
   {
      string[] raw = ["x", "y", "z"];
      SequenceArray<string> a = ["x", "y", "z"];
      SequenceArray<string> b = new SequenceArray<string>(["x", "y", "z"]);
      SequenceArray<string> c = new SequenceArray<string>(["x", "y"]);
      SequenceArray<string> d = new SequenceArray<string>(["x", "w", "z"]);
      SequenceArray<string> empty = new SequenceArray<string>(ReadOnlySpan<string>.Empty);
      SequenceArray<string> fromSpan = new SequenceArray<string>(raw.AsSpan());

      await Assert.That(a == b).IsTrue();
      await Assert.That(a == fromSpan).IsTrue();
      await Assert.That(a != c).IsTrue();
      await Assert.That(a != d).IsTrue();
      await Assert.That(a.Equals((object)b)).IsTrue();
      await Assert.That(a.Equals("not-a-seq")).IsFalse();
      await Assert.That(a.GetHashCode()).IsEqualTo(b.GetHashCode());
      await Assert.That(a.Count).IsEqualTo(3);
      await Assert.That(a.Length).IsEqualTo(3);
      await Assert.That(a[1]).IsEqualTo("y");
      await Assert.That(empty.Count).IsEqualTo(0);

      ReadOnlySpan<string> span = a;
      var spanLen = span.Length;
      await Assert.That(spanLen).IsEqualTo(3);

      IReadOnlyList<string> list = a;
      await Assert.That(list[2]).IsEqualTo("z");
      await Assert.That(list.ToList().SequenceEqual(["x", "y", "z"])).IsTrue();
   }

   [Test]
   public async Task CodeTextWriterHandlesIndentsBodiesMultiLineConditionalAndInterpolatedWrites()
   {
      var (text, threwNegativeIndent) = RenderSampleCode();

      await Assert.That(threwNegativeIndent).IsTrue();
      await Assert.That(text.Contains("#nullable enable", StringComparison.Ordinal)).IsTrue();
      await Assert.That(text.Contains("using System;", StringComparison.Ordinal)).IsTrue();
      await Assert.That(text.Contains("namespace TestNs;", StringComparison.Ordinal)).IsTrue();
      await Assert.That(text.Contains("var a = 1;", StringComparison.Ordinal)).IsTrue();
      await Assert.That(text.Contains("skipped", StringComparison.Ordinal)).IsFalse();
      await Assert.That(text.Contains("var b = 2;", StringComparison.Ordinal)).IsTrue();
      await Assert.That(text.Contains("   line2", StringComparison.Ordinal)).IsTrue();
      await Assert.That(text.Contains("var c = 123;", StringComparison.Ordinal)).IsTrue();
      await Assert.That(text.Contains("};", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task DiagnosticBuilderCoversCreateSingleEmptyBuildAndPostDisposeGuards()
   {
      var empty = DiagnosticBuilder<int>.CreateEmpty();
      var single = DiagnosticBuilder<int>.CreateSingle("BP0001", null, "arg1", "arg2");

      await Assert.That(empty.HasValue).IsFalse();
      await Assert.That(empty.Diagnostics.Count).IsEqualTo(0);
      await Assert.That(single.HasValue).IsFalse();
      await Assert.That(single.Diagnostics.Count).IsEqualTo(1);
      await Assert.That(single.Diagnostics[0].DiagnosticId).IsEqualTo("BP0001");

      var builder = DiagnosticBuilder<int>.Create(2);
      await Assert.That(builder.HasDiagnostics).IsFalse();

      builder.Add("BP0002", null, "TypeA");
      await Assert.That(builder.HasDiagnostics).IsTrue();

      var builtVal = builder.Build(99);
      await Assert.That(builtVal.HasValue).IsTrue();
      await Assert.That(builtVal.Value).IsEqualTo(99);
      await Assert.That(builtVal.Diagnostics.Count).IsEqualTo(1);

      builder.Dispose();
      builder.Dispose();

      await Assert.That(() => builder.Add("BP0003", null)).Throws<ObjectDisposedException>();
      await Assert.That(() => builder.Build()).Throws<InvalidOperationException>();
      await Assert.That(() => builder.Build(1)).Throws<InvalidOperationException>();
   }

   private static (int Len, int SpanLen, bool AllZero, bool ThrewAfterDispose) ExerciseSpanOwner(int size)
   {
      var owner = new SpanOwner<byte>(size, clearArray: true);
      int len;
      int spanLen;
      var allZero = true;

      try
      {
         len = owner.Length;
         spanLen = owner.Span.Length;

         for (var i = 0; i < size; i++)
         {
            if (owner.Span[i] != 0)
            {
               allZero = false;
               break;
            }
         }
      }
      finally
      {
         owner.Dispose();
         owner.Dispose();
      }

      var threw = false;

      try
      {
         _ = owner.Length;
      }
      catch (ObjectDisposedException)
      {
         threw = true;
      }

      return (len, spanLen, allZero, threw);
   }

   private static (bool ThrewNegative, int WrappedLen, int WrittenVal) ExerciseSpanOwnerEdge()
   {
      var threwNegative = false;

      try
      {
         using var bad = new SpanOwner<byte>(-1);
      }
      catch (ArgumentOutOfRangeException)
      {
         threwNegative = true;
      }

      Span<int> stack = stackalloc int[4];
      using var wrapped = new SpanOwner<int>(stack);
      wrapped.Span[2] = 77;
      return (threwNegative, wrapped.Length, stack[2]);
   }

   private static (int PeekLen, int FinalPos, bool EndsWithXyz, bool ThrewDisposed) ExerciseBufferWriter(int initialCap, int writeCount)
   {
      Span<char> stack = stackalloc char[initialCap];
      var writer = new BufferWriter<char>(stack, initialMinGrowCapacity: 32);
      int peekLen;
      int finalPos;
      bool endsWithXyz;

      try
      {
         writer.Fill('!');
         writer.Write([]);

         for (var i = 0; i < writeCount; i++)
         {
            writer.Add((char)('a' + (i % 26)));
         }

         var acquired = writer.AcquireSpan(3, movePosition: true);
         acquired[0] = 'X';
         acquired[1] = 'Y';
         acquired[2] = 'Z';

         peekLen = writer.AcquireSpan(2, movePosition: false).Length;
         finalPos = writer.Position;
         endsWithXyz = writer.WrittenSpan.EndsWith("XYZ".AsSpan());
      }
      finally
      {
         writer.Dispose();
         writer.Dispose();
      }

      var threw = false;

      try
      {
         _ = writer.Position;
      }
      catch (ObjectDisposedException)
      {
         threw = true;
      }

      return (peekLen, finalPos, endsWithXyz, threw);
   }

   private static (int Pos, int Last) ExerciseHeapBufferWriter()
   {
      var writer = new BufferWriter<int>(4);

      try
      {
         for (var i = 0; i < 40; i++)
         {
            writer.Add(i);
         }

         return (writer.Position, writer.WrittenSpan[39]);
      }
      finally
      {
         writer.Dispose();
      }
   }

   private static (string Text, bool ThrewNegativeIndent) RenderSampleCode()
   {
      Span<char> buf = stackalloc char[16];
      Span<char> indent = stackalloc char[4];
      var writer = new CodeTextWriter(buf, indent);

      try
      {
         WriteSample(ref writer);
         var text = writer.ToString();
         var threwNegative = false;

         try
         {
            writer.DownIndent();
         }
         catch (ArgumentOutOfRangeException)
         {
            threwNegative = true;
         }

         return (text, threwNegative);
      }
      finally
      {
         writer.Dispose();
      }
   }

   private static void WriteSample(ref CodeTextWriter writer)
   {
      writer.WriteAutoGeneratedOpen();
      writer.WriteAutoGeneratedClose();
      writer.WriteEnableNullable(true);
      writer.WriteUsing("System");
      writer.WriteNamespace("TestNs");
      writer.WriteLine("public class Demo");
      writer.OpenBody();
      writer.WriteLineIf(true, "var a = 1;");
      writer.WriteLineIf(false, "var skipped = 0;");
      writer.WriteLineIf(true);
      writer.WriteIf(true, "var b = ");
      writer.WriteIf(false, "nope");
      writer.WriteChar('2');
      writer.WriteLine(";");
      writer.WriteLine("line1\nline2", multiLine: true);
      writer.WriteLineInterpolated($"var c = {123};");
      writer.CloseBodySemicolon();
   }
}
