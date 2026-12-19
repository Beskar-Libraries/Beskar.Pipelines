using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Tests.Fixtures;

[RawPipeline]
public readonly record struct TestPingQuery(int Value) : IQuery<int>;
