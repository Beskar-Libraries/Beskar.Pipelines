namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Strips all default unconditional stages from this request's compiled pipeline, wiring only stages explicitly opted in by attributes or interfaces.
/// Ideal for bare-metal endpoints such as health probes or high-frequency internal pings.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RawPipelineAttribute : Attribute;
