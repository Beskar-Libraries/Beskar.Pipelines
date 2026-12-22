using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Tests.Fixtures;

public readonly record struct UnhandledStructEvent(int Code) : IEvent;
