using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Tests.Fixtures;

public sealed record TestStreamQuery(int Count) : IStreamQuery<int>;
