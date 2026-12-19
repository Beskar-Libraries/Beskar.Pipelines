using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Benchmarks.Requests;

[Authorize(Roles = ["admin"])]
[ConcurrencyLimit("bench-conc", 1024)]
[RateLimit("bench-rate", 1_000_000_000, 3600)]
public readonly record struct BenchProtectedCommand(int Value)
   : ICommand<PipelineResult<int>>, IValidatable
{
   public bool TryValidate(IPipelineLocalizer localizer, string language, out PipelineError error)
   {
      if (Value < 0)
      {
         error = PipelineError.Validation("val.neg", "Must be non-negative.");
         return false;
      }

      error = default;
      return true;
   }
}
