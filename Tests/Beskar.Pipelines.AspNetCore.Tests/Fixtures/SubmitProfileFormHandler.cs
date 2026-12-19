using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed class SubmitProfileFormHandler : ICommandHandler<SubmitProfileFormCommand, PipelineResult<SubmitProfileFormResponse>>
{
   public async ValueTask<PipelineResult<SubmitProfileFormResponse>> HandleAsync(
      SubmitProfileFormCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      var fileCount = 0;
      var firstContent = string.Empty;

      if (context.Transport.TryGetFeature<IFormTransport>(out var form))
      {
         fileCount = form.Files.Count;

         if (fileCount > 0)
         {
            using var stream = form.Files[0].OpenReadStream();
            using var reader = new StreamReader(stream);
            firstContent = await reader.ReadToEndAsync(ct);
         }
      }

      return PipelineResult<SubmitProfileFormResponse>.Ok(new SubmitProfileFormResponse(
         command.Tenant,
         command.Name,
         command.Age,
         command.Priority,
         command.Bio,
         fileCount,
         firstContent));
   }
}
