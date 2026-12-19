using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.Contracts.Models;

namespace Beskar.Pipelines.Benchmarks.Support;

public sealed class NoOpAuditSink : IAuditSink
{
   private long _count;

   public long Count => Volatile.Read(ref _count);

   public ValueTask WriteAsync(AuditRecord record, CancellationToken ct = default)
   {
      Interlocked.Increment(ref _count);
      return ValueTask.CompletedTask;
   }

   public ValueTask WriteBatchAsync(IReadOnlyList<AuditRecord> records, CancellationToken ct = default)
   {
      Interlocked.Add(ref _count, records.Count);
      return ValueTask.CompletedTask;
   }
}
