using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.Core.Requests;

[Authorize(Roles = ["member", "admin"])]
[RateLimit("orders", 2, 60)]
[Idempotent(300, RequireKey = true)]
[ConcurrencyLimit("orders", 4)]
public sealed record PlaceOrderCommand(string Sku, int Quantity)
   : ICommand<PipelineResult<OrderReceipt>>, IValidatable
{
   public bool TryValidate(IPipelineLocalizer localizer, string language, out PipelineError error)
   {
      if (string.IsNullOrWhiteSpace(Sku) || Quantity <= 0)
      {
         error = PipelineError.Validation("validation.failed", localizer.GetString(language, "validation.failed"));
         return false;
      }

      error = default;
      return true;
   }
}
