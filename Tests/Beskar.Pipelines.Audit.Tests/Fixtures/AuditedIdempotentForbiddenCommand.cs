using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

[Authorize]
[Idempotent(60)]
[Audited("idem.forbidden")]
public sealed record AuditedIdempotentForbiddenCommand(string Key) : ICommand<PipelineResult<int>>;
