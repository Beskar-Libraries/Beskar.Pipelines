using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

[Authorize]
[Idempotent(60, RequireKey = false)]
[Audited("custom.org_op", ScopeType = "org")]
public sealed record AuditedScopedIdempotentCommand(string Value) : ICommand<PipelineResult<string>>;
