using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Example.Core.Requests;

public sealed record CountdownStreamQuery(int Count) : IStreamQuery<string>;
