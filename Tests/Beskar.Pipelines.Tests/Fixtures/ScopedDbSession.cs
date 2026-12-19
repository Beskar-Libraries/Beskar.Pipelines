namespace Beskar.Pipelines.Tests.Fixtures;

public sealed class ScopedDbSession
{
   public Guid InstanceId { get; } = Guid.NewGuid();

   public bool TransactionStarted { get; set; }

   public bool Committed { get; set; }

   public bool RolledBack { get; set; }
}
