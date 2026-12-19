using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[Idempotent(60, RequireKey = true)]
public sealed record TestConcurrentIdempotentCommand(
   TaskCompletionSource? Started = null,
   TaskCompletionSource? Release = null,
   bool FailTransient = false,
   bool FailConflict = false) : ICommand<PipelineResult<int>>;
