using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[Pipeline("trace")]
[Authorize(Roles = ["admin"])]
[PipelineTimeout(500)]
[PipelineRetry(2, 0)]
[ConcurrencyLimit("trace-conc", 2)]
[RateLimit("trace-rate", 2, 60)]
[CacheResponse(60, VaryByLanguage = true, VaryByPrincipal = true)]
[Idempotent(60, RequireKey = false)]
public sealed record TestFullComboCommand(int Value, bool ShouldFail = false, bool ShouldThrow = false)
   : ICommand<PipelineResult<int>>, IValidatable
{
   public bool TryValidate(IPipelineLocalizer localizer, string language, out PipelineError error)
   {
      if (Value < 0)
      {
         error = PipelineError.Validation("combo.neg", "Negative.");
         return false;
      }

      error = default;
      return true;
   }
}
