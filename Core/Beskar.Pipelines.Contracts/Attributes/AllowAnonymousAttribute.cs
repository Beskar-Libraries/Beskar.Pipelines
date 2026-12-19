namespace Beskar.Pipelines.Contracts.Attributes;

/// <summary>
/// Marks a request as anonymous at compile time, omitting <c>AuthorizationStage</c> and any custom stage with <c>HonorAllowAnonymous = true</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AllowAnonymousAttribute : Attribute;
