using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Tests.Fixtures;

[Authorize]
[AllowAnonymous]
public sealed record TestAllowAnonStreamQuery(int Count) : IStreamQuery<int>;
