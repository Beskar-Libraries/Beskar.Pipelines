using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Orders.Module.Requests;

[Authorize(Roles = ["member", "admin"])]
public sealed record PlaceOrderCommand(string Sku, int Quantity, decimal UnitPrice)
   : ICommand<PipelineResult<OrderReceipt>>, IValidatable
{
   public bool TryValidate(IPipelineLocalizer localizer, string language, out PipelineError error)
   {
      if (string.IsNullOrWhiteSpace(Sku) || Quantity <= 0 || UnitPrice <= 0m)
      {
         error = PipelineError.Validation("validation.failed", localizer.GetString(language, "validation.failed"));
         return false;
      }

      error = default;
      return true;
   }
}
