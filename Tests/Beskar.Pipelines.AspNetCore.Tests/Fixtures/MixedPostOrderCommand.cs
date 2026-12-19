using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

[HttpEndpoint("POST", "/orders/{tenant}", SuccessStatusCode = 201)]
public sealed record MixedPostOrderCommand(
   [property: FromRouteParam("tenant")] string Tenant,
   [property: FromQueryParam("priority")] TestPriority Priority,
   [property: FromHeaderParam("X-Client")] string? Client,
   [property: FromCookieParam("pref")] string? Preference,
   string Sku,
   decimal Amount)
   : ICommand<PipelineResult<MixedPostOrderResponse>>, IValidatable
{
   public bool TryValidate(IPipelineLocalizer localizer, string language, out PipelineError error)
   {
      if (Amount <= 0m)
      {
         error = PipelineError.Validation("order.amount_invalid", "Amount must be positive.");
         return false;
      }

      error = default;
      return true;
   }
}
