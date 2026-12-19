using Beskar.Pipelines.Contracts.Attributes;
using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.Example.AspNetCore.Requests;

[AllowAnonymous]
[HttpEndpoint("POST", "/api/auth/login")]
public sealed record LoginCommand(string Username, string Password)
   : ICommand<PipelineResult<LoginResponse>>, IValidatable
{
   public bool TryValidate(IPipelineLocalizer localizer, string language, out PipelineError error)
   {
      if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
      {
         error = PipelineError.Validation("validation.failed", localizer.GetString(language, "validation.failed"));
         return false;
      }

      error = default;
      return true;
   }
}
