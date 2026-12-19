using Beskar.Pipelines.Audit.Attributes;
using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Audit.Tests.Fixtures;

[Authorize(Roles = ["admin"])]
[Audited("admin.action", Category = "Admin")]
public sealed record AuditedAdminCommand(bool ReturnForbidden = false) : ICommand<PipelineResult<string>>;
