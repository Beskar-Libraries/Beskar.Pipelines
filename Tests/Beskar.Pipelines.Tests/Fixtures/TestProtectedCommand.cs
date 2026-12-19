using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Tests.Fixtures;

[Authorize(Roles = ["admin"], Scopes = ["orders:write"])]
[RateLimit("orders", 2, 60)]
[ConcurrencyLimit("orders", 2)]
public sealed record TestProtectedCommand(int Amount)
   : ICommand<PipelineResult<int>>, IValidatable
{
   public bool TryValidate(IPipelineLocalizer localizer, string language, out PipelineError error)
   {
      if (Amount <= 0)
      {
         error = PipelineError.Validation("validation.failed", localizer.GetString(language, "validation.failed"));
         return false;
      }

      error = default;
      return true;
   }
}
