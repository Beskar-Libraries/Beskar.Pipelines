using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;

namespace Beskar.Pipelines.Tests.Fixtures;

[Authorize(Roles = ["admin"], Scopes = ["events:read"])]
public sealed record TestAuthorizedStreamQuery(int Count) : IStreamQuery<string>;
