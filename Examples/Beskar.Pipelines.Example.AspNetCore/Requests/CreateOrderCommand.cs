using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.AspNetCore.Requests;

[Authorize(Roles = ["member", "admin"])]
[Idempotent(300, RequireKey = true)]
[RateLimit("orders", 10, 60)]
[HttpEndpoint("POST", "/api/orders", SuccessStatusCode = 201)]
public sealed record CreateOrderCommand(string Sku, int Quantity)
   : ICommand<PipelineResult<OrderCreatedResponse>>, IValidatable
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
