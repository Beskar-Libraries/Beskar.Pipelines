using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[ConcurrencyLimit("gated-conc", 1)]
[Idempotent(60, RequireKey = false)]
public sealed record TestBlockingCommand(TaskCompletionSource Started, TaskCompletionSource Release, bool ThrowOnRelease = false)
   : ICommand<PipelineResult<int>>;
