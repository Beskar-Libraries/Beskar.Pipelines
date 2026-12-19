using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[Idempotent(60, RequireKey = true, ValidatePayload = true)]
public sealed record TestValidatedIdempotentCommand(string Sku, int Quantity) : ICommand<PipelineResult<string>>;
