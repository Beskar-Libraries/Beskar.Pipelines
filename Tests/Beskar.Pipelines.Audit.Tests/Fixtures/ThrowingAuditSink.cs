using Beskar.Audit.Contracts.Interfaces;
using Beskar.Audit.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

public sealed class ThrowingAuditSink : IAuditSink
{
   public ValueTask WriteAsync(AuditRecord record, CancellationToken ct = default)
      => throw new IOException("audit-sink-offline");

   public ValueTask WriteBatchAsync(IReadOnlyList<AuditRecord> records, CancellationToken ct = default)
      => throw new IOException("audit-sink-offline");
}
