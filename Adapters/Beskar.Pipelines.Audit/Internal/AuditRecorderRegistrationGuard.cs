using Beskar.Audit.Contracts.Interfaces;

namespace Beskar.Pipelines.Audit.Internal;

internal sealed class AuditRecorderRegistrationGuard
{
   public AuditRecorderRegistrationGuard(IAuditRecorder recorder)
   {
      ArgumentNullException.ThrowIfNull(recorder);
   }
}
