namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Marks a domain event to be forwarded to an optional <c>IExternalEventBridge</c> (such as MQTT or an outbox) after local fan-out.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class DistributedEventAttribute(string topic) : Attribute
{
   /// <summary>Target topic or channel name.</summary>
   public string Topic { get; } = topic;
}
