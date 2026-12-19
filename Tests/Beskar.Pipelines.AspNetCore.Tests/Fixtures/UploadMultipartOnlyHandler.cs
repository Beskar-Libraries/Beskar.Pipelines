using Beskar.Pipelines.Contracts.Interfaces;
using Beskar.Pipelines.Contracts.Models;

namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed class UploadMultipartOnlyHandler : ICommandHandler<UploadMultipartOnlyCommand, PipelineResult<long>>
{
   public ValueTask<PipelineResult<long>> HandleAsync(
      UploadMultipartOnlyCommand command,
      PipelineContext context,
      CancellationToken ct)
   {
      if (!context.Transport.TryGetFeature<IFormTransport>(out var form))
      {
         return ValueTask.FromResult(PipelineResult<long>.Fail(PipelineError.Validation("form.missing", "No form attached.")));
      }

      long total = 0;

      for (var i = 0; i < form.Files.Count; i++)
      {
         total += form.Files[i].Length;
      }

      return ValueTask.FromResult(PipelineResult<long>.Ok(total));
   }
}
