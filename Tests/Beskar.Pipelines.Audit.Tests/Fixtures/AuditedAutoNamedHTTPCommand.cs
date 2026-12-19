using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

[Audited(RecordFailures = false, RecordExceptions = false)]
public sealed record AuditedAutoNamedHTTPCommand(bool Fail = false, bool Throw = false)
   : ICommand<PipelineResult<int>>;
